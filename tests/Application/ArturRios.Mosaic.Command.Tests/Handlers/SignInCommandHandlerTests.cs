using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Sessions;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Mosaic.Shared.Security;
using ArturRios.Output;
using ArturRios.Util.Test.Attributes;
using Microsoft.Extensions.Logging;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Handlers;

public class SignInCommandHandlerTests
{
    private readonly SignInTestBed _bed = new();

    private SignInCommandHandler Handler(DeviceSignInFactory? signIn = null) =>
        new(_bed.Heimdall.Object, signIn?.Invoke() ?? _bed.DeviceSignIn(), _bed.Limiter.Object,
            _bed.Logger<SignInCommandHandler>());

    private delegate DeviceSignIn DeviceSignInFactory();

    private void HeimdallWasNotAsked() =>
        _bed.Heimdall.Verify(x => x.SignInAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);

    [UnitFact]
    public async Task GivenTheRightCredentials_WhenSigningIn_ThenTheAccountKeepsThePersonsNameAndEmail()
    {
        // Act
        await Handler().HandleAsync(SignInCommands.Valid());

        // Assert
        var account = Assert.Single(_bed.Accounts.Query());
        Assert.Equal(SignInTestBed.Profile.Name, account.Name);
        Assert.Equal(SignInTestBed.Profile.Email, account.Email);
        _bed.Heimdall.Verify(x => x.ReadOwnProfileAsync(SignInTestBed.HeimdallToken, HeimdallIdentityKind.Person,
            SignInTestBed.Person, It.IsAny<CancellationToken>()));
        _bed.NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenTheRightCredentialsOfAnIdentityWithoutAnAccount_WhenSigningIn_ThenTheAccountAndTheDeviceAreCreatedAndASessionIsReturned()
    {
        // Act
        var output = await Handler().HandleAsync(SignInCommands.Valid());

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([IdentityMessages.SignedIn], output.Messages);
        var account = Assert.Single(_bed.Accounts.Query());
        Assert.Equal(SignInTestBed.Person, account.HeimdallIdentityId);
        Assert.Equal(SignInTestBed.Now, account.CreatedAt);
        var device = Assert.Single(account.Devices);
        Assert.Equal("Ada's phone", device.Name);
        Assert.Equal(DevicePlatform.Android, device.Platform);
        Assert.Equal(DeviceClient.App, device.Client);
        Assert.Equal(DeviceKind.Full, device.Kind);
        Assert.Equal(Convert.FromBase64String(RegisterCommands.EncryptionKey), device.EncryptionPublicKey);
        Assert.Equal(Convert.FromBase64String(RegisterCommands.SigningKey), device.SigningPublicKey);
        Assert.Equal(SignInTestBed.Renewal.Hash, device.Session.RenewalTokenHash);

        var session = output.Data!;
        Assert.False(session.RequiresTwoFactor);
        Assert.Null(session.ChallengeToken);
        Assert.Equal(account.PublicId, session.AccountId);
        Assert.Equal(device.PublicId, session.DeviceId);
        Assert.Equal(SignInTestBed.Access.Token, session.AccessToken);
        Assert.Equal(SignInTestBed.Access.ExpiresAt, session.AccessTokenExpiresAt);
        Assert.Equal(SignInTestBed.Renewal.Token, session.RenewalToken);
        Assert.Equal(SignInTestBed.Renewal.ExpiresAt, session.RenewalTokenExpiresAt);
        Assert.False(session.HasVault);
        _bed.AccessTokens.Verify(x => x.Issue(new DeviceSessionIdentity(account.PublicId, device.PublicId, DeviceKind.Full)));
        _bed.NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenAnEmailWithSpacesAndCapitals_WhenSigningIn_ThenHeimdallIsGivenItTrimmedAndTheLimiterCountsItLowercased()
    {
        // Act
        await Handler().HandleAsync(SignInCommands.Valid(x => x.Email = "  Ada@Example.com "));

        // Assert
        _bed.Heimdall.Verify(x => x.SignInAsync("Ada@Example.com", SignInCommands.Password, It.IsAny<CancellationToken>()));
        _bed.Limiter.Verify(x => x.TryAcquire(SignInCommandHandler.RateLimitScope, "ada@example.com"));
    }

    [UnitFact]
    public async Task GivenAnIdentityThatAlreadyHasAnAccount_WhenSigningIn_ThenTheDeviceJoinsThatAccount()
    {
        // Arrange
        var existing = Account.Open(SignInTestBed.Person, SignInTestBed.Now.AddDays(-3));
        await _bed.Accounts.CreateAsync(existing, TestContext.Current.CancellationToken);

        // Act
        var output = await Handler().HandleAsync(SignInCommands.Valid());

        // Assert
        Assert.True(output.Success);
        Assert.Same(existing, Assert.Single(_bed.Accounts.Query()));
        Assert.Same(existing, Assert.Single(_bed.Devices.Query()).Account);
        Assert.Equal(existing.PublicId, output.Data!.AccountId);
    }

    [UnitFact]
    public async Task GivenNothingAtAll_WhenSigningIn_ThenTheMissingFieldsAreNamedAndHeimdallIsNotAsked()
    {
        // Act
        var output = await Handler().HandleAsync(new SignInCommand());

        // Assert
        Assert.Equal([IdentityMessages.EmailRequired, IdentityMessages.PasswordRequired, IdentityMessages.DeviceRequired],
            output.Errors);
        HeimdallWasNotAsked();
        _bed.NothingWasCreated();
    }

    [UnitFact]
    public async Task GivenTooManyAttemptsForTheEmail_WhenSigningIn_ThenTheCallerIsAskedToWaitAndHeimdallIsNotAsked()
    {
        // Arrange
        _bed.Limiter.Setup(x => x.TryAcquire(SignInCommandHandler.RateLimitScope, SignInCommands.Email)).Returns(false);

        // Act
        var output = await Handler().HandleAsync(SignInCommands.Valid());

        // Assert
        Assert.Equal([IdentityMessages.TooManyAttempts], output.Errors);
        Assert.Equal(TimeSpan.FromMinutes(5), Assert.IsAssignableFrom<IRateLimitedOutput>(output).RetryAfter);
        HeimdallWasNotAsked();
    }

    [UnitFact]
    public async Task GivenAnIdentityWithTwoFactor_WhenSigningIn_ThenTheChallengeAndItsMethodsAreReturnedAndNothingIsCreated()
    {
        // Arrange
        _bed.HeimdallSignsIn(SignInTestBed.Challenged(SignInCommands.ChallengeToken, "App", "Email"));

        // Act
        var output = await Handler().HandleAsync(SignInCommands.Valid());

        // Assert
        Assert.True(output.Success);
        Assert.Equal([IdentityMessages.TwoFactorRequired], output.Messages);
        var challenge = output.Data!;
        Assert.True(challenge.RequiresTwoFactor);
        Assert.Equal(SignInCommands.ChallengeToken, challenge.ChallengeToken);
        Assert.Equal(["App", "Email"], challenge.TwoFactorMethods);
        Assert.Null(challenge.AccessToken);
        Assert.Null(challenge.RenewalToken);
        Assert.Null(challenge.AccountId);
        _bed.NothingWasCreated();
        _bed.NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenAChallengeNamingAMethodMosaicDoesNotKnow_WhenSigningIn_ThenOnlyTheKnownMethodsAreReturned()
    {
        // Arrange
        _bed.HeimdallSignsIn(SignInTestBed.Challenged(SignInCommands.ChallengeToken, "Sms", "Email"));

        // Act
        var output = await Handler().HandleAsync(SignInCommands.Valid());

        // Assert
        Assert.Equal(["Email"], output.Data!.TwoFactorMethods);
    }

    [UnitTheory]
    [InlineData("wrong email or password (AF-02)")]
    [InlineData("an identity locked after repeated failures (AF-03), which Heimdall answers alike")]
    [InlineData("an identity of another scope (AF-04), which Heimdall does not find in Mosaic's")]
    public async Task GivenHeimdallRefusesTheCredentials_WhenSigningIn_ThenTheyAreWrongWithoutSayingWhichAndNothingIsCreated(
        string why)
    {
        // Arrange
        _bed.HeimdallSignsIn(SignInTestBed.Refused(401, "Invalid credentials."));

        // Act
        var output = await Handler().HandleAsync(SignInCommands.Valid());

        // Assert
        Assert.True(output.Errors.SequenceEqual([IdentityMessages.CredentialsWrong]), why);
        _bed.NothingWasCreated();
        _bed.NothingSecretWasLogged();
    }

    public static TheoryData<string, HeimdallTokenReading> TokensOutsideMosaic() => new()
    {
        { "an identity of another scope", HeimdallTokenReading.OutsideScope },
        { "a Scope Admin, whose sign-in is UC-77's", HeimdallTokenReading.Trusted(new HeimdallIdentity(SignInTestBed.Person, HeimdallRole.ScopeAdmin)) }
    };

    [UnitTheory]
    [MemberData(nameof(TokensOutsideMosaic))]
    public async Task GivenATokenOfAnIdentityThatIsNotAUserOfMosaicsScope_WhenSigningIn_ThenTheCredentialsAreWrong(
        string why, HeimdallTokenReading reading)
    {
        // Arrange
        _bed.TokenReads(reading);

        // Act
        var output = await Handler().HandleAsync(SignInCommands.Valid());

        // Assert
        Assert.True(output.Errors.SequenceEqual([IdentityMessages.CredentialsWrong]), why);
        _bed.NothingWasCreated();
    }

    [UnitFact]
    public async Task GivenATokenThatCannotBeTrusted_WhenSigningIn_ThenSignInIsUnavailableAndNothingIsCreated()
    {
        // Arrange
        _bed.TokenReads(HeimdallTokenReading.Untrusted);

        // Act
        var output = await Handler().HandleAsync(SignInCommands.Valid());

        // Assert
        Assert.Equal([IdentityMessages.SignInUnavailable], output.Errors);
        _bed.NothingWasCreated();
    }

    [UnitFact]
    public async Task GivenAnIdentityWhoseProcessingIsRestricted_WhenSigningIn_ThenSignInIsUnavailableAndOnlyTheRestrictionIsLogged()
    {
        // Arrange
        _bed.HeimdallSignsIn(SignInTestBed.SignedIn(SignInTestBed.HeimdallToken, restricted: true));

        // Act
        var output = await Handler().HandleAsync(SignInCommands.Valid());

        // Assert
        Assert.Equal([IdentityMessages.SignInUnavailable], output.Errors);
        _bed.NothingWasCreated();
        var entry = Assert.Single(_bed.Logs.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("restricted", entry.Message);
        _bed.NothingSecretWasLogged();
        _bed.Tokens.Verify(x => x.ReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [UnitFact]
    public async Task GivenHeimdallRefusesForTooManyAttempts_WhenSigningIn_ThenTheCallerWaitsAsLongAsHeimdallSaid()
    {
        // Arrange
        _bed.HeimdallSignsIn(HeimdallResult<HeimdallAnswer<HeimdallSignIn>>.Answer(429, null, TimeSpan.FromSeconds(42)));

        // Act
        var output = await Handler().HandleAsync(SignInCommands.Valid());

        // Assert
        Assert.Equal([IdentityMessages.TooManyAttempts], output.Errors);
        Assert.Equal(TimeSpan.FromSeconds(42), Assert.IsAssignableFrom<IRateLimitedOutput>(output).RetryAfter);
        _bed.NothingWasCreated();
    }

    public static TheoryData<string, HeimdallResult<HeimdallAnswer<HeimdallSignIn>>> UnexpectedSignIns() => new()
    {
        { "unreachable", SignInTestBed.Failed(HeimdallFailure.Unavailable) },
        { "outside its contract", SignInTestBed.Failed(HeimdallFailure.UnexpectedResponse) },
        { "a 400 it should not give", SignInTestBed.Refused(400, "Email is not valid.") },
        { "a 403", SignInTestBed.Refused(403) },
        { "a 200 without a body", HeimdallResult<HeimdallAnswer<HeimdallSignIn>>.Answer(200, null) },
        { "a 200 without a token", SignInTestBed.SignedIn(null) },
        { "a challenge without its token", SignInTestBed.Challenged(null, "App") },
        { "a 201", HeimdallResult<HeimdallAnswer<HeimdallSignIn>>.Answer(201, null) }
    };

    [UnitTheory]
    [MemberData(nameof(UnexpectedSignIns))]
    public async Task GivenHeimdallUnavailableOrUnexpected_WhenSigningIn_ThenSignInIsUnavailableAndHeimdallsTextIsNotPassedOn(
        string why, HeimdallResult<HeimdallAnswer<HeimdallSignIn>> result)
    {
        // Arrange
        _bed.HeimdallSignsIn(result);

        // Act
        var output = await Handler().HandleAsync(SignInCommands.Valid());

        // Assert
        Assert.True(output.Errors.SequenceEqual([IdentityMessages.SignInUnavailable]), why);
        _bed.NothingWasCreated();
        _bed.NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenTheAccountCannotBeSaved_WhenSigningIn_ThenSignInIsUnavailableAndTheFailureIsLogged()
    {
        // Arrange
        var accounts = new Mock<IAsyncRepository<Account, long>>();
        accounts.Setup(x => x.Query()).Returns(_bed.Accounts.Query());
        accounts.Setup(x => x.CreateAsync(It.IsAny<Account>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DataOutput<long>.New.WithError("Unique violation."));

        // Act
        var output = await Handler(() => _bed.DeviceSignIn(accounts: accounts.Object)).HandleAsync(SignInCommands.Valid());

        // Assert
        Assert.Equal([IdentityMessages.SignInUnavailable], output.Errors);
        Assert.Contains(_bed.Logs.Entries, entry => entry.Level == LogLevel.Error);
        _bed.NothingSecretWasLogged();
    }
}
