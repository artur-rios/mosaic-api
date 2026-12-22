using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Util.Test.Attributes;
using Microsoft.Extensions.Logging;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Handlers;

public class GoogleSignInCommandHandlerTests
{
    // Heimdall's own messages for UC-25's refusals (its AuthMessages).
    private const string GoogleAuthenticationFailed = "Google authentication failed.";
    private const string GoogleSignInUnavailable = "Google sign-in is not available for this scope.";
    private const string GoogleEmailNotVerified = "Google sign-up requires a verified email address.";
    private const string RegistrationByInvitationOnly = "This scope accepts registrations by invitation only.";
    private const string InvitationCodeInvalid = "This invitation code is not valid.";
    private const string ScopeNotAcceptingAccounts = "This app isn't accepting new accounts right now.";

    private readonly SignInTestBed _bed = new();

    private GoogleSignInCommandHandler Handler() =>
        new(_bed.Heimdall.Object, _bed.DeviceSignIn(), _bed.Limiter.Object, _bed.Logger<GoogleSignInCommandHandler>());

    private void HeimdallWasNotAsked() =>
        _bed.Heimdall.Verify(
            x => x.GoogleSignInAsync(It.IsAny<HeimdallGoogleSignInRequest>(), It.IsAny<CancellationToken>()),
            Times.Never);

    [UnitFact]
    public async Task GivenTheFirstGoogleSignInWithAnInvitation_WhenSignedIn_ThenTheAccountAndTheDeviceAreCreatedAndASessionIsReturned()
    {
        // Act
        var output = await Handler().HandleAsync(SignInCommands.Google());

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([IdentityMessages.SignedIn], output.Messages);
        var account = Assert.Single(_bed.Accounts.Query());
        Assert.Equal(SignInTestBed.Person, account.HeimdallIdentityId);
        var device = Assert.Single(account.Devices);
        Assert.Equal(DeviceKind.Full, device.Kind);
        Assert.Equal(DevicePlatform.Android, device.Platform);
        var session = output.Data!;
        Assert.False(session.RequiresTwoFactor);
        Assert.Equal(account.PublicId, session.AccountId);
        Assert.Equal(device.PublicId, session.DeviceId);
        Assert.Equal(SignInTestBed.Access.Token, session.AccessToken);
        Assert.Equal(SignInTestBed.Renewal.Token, session.RenewalToken);
        Assert.False(session.HasVault);
        _bed.Heimdall.Verify(x => x.GoogleSignInAsync(
            new HeimdallGoogleSignInRequest(SignInCommands.GoogleIdToken(), SignInCommands.Nonce, SignInCommands.InvitationCode),
            It.IsAny<CancellationToken>()));
        _bed.NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenAGoogleSignIn_WhenSignedIn_ThenTheGoogleUsersOwnRecordGivesTheAccountItsNameAndEmail()
    {
        // Act
        await Handler().HandleAsync(SignInCommands.Google());

        // Assert
        var account = Assert.Single(_bed.Accounts.Query());
        Assert.Equal(SignInTestBed.Profile.Name, account.Name);
        Assert.Equal(SignInTestBed.Profile.Email, account.Email);
        _bed.Heimdall.Verify(x => x.ReadOwnProfileAsync(SignInTestBed.HeimdallToken, HeimdallIdentityKind.GoogleUser,
            SignInTestBed.Person, It.IsAny<CancellationToken>()));
    }

    [UnitFact]
    public async Task GivenAGoogleIdentityThatAlreadyHasAnAccount_WhenSignedInWithoutACode_ThenTheDeviceJoinsThatAccount()
    {
        // Arrange
        var existing = Account.Open(SignInTestBed.Person, SignInTestBed.Now.AddDays(-3));
        await _bed.Accounts.CreateAsync(existing, TestContext.Current.CancellationToken);

        // Act
        var output = await Handler().HandleAsync(SignInCommands.Google(x => x.InvitationCode = null));

        // Assert
        Assert.True(output.Success);
        Assert.Same(existing, Assert.Single(_bed.Accounts.Query()));
        Assert.Equal(existing.PublicId, output.Data!.AccountId);
        _bed.Heimdall.Verify(x => x.GoogleSignInAsync(
            new HeimdallGoogleSignInRequest(SignInCommands.GoogleIdToken(), SignInCommands.Nonce, null),
            It.IsAny<CancellationToken>()));
    }

    [UnitFact]
    public async Task GivenABlankNonceAndACodeWithSpaces_WhenSignedIn_ThenHeimdallIsGivenNoNonceAndTheCodeTrimmed()
    {
        // Act
        await Handler().HandleAsync(SignInCommands.Google(x =>
        {
            x.Nonce = " ";
            x.InvitationCode = "  MOSA-ICIN-VITE ";
        }));

        // Assert
        _bed.Heimdall.Verify(x => x.GoogleSignInAsync(
            new HeimdallGoogleSignInRequest(SignInCommands.GoogleIdToken(), null, SignInCommands.InvitationCode),
            It.IsAny<CancellationToken>()));
    }

    [UnitFact]
    public async Task GivenAGoogleToken_WhenSignedIn_ThenTheLimiterCountsItsSubjectAndNotTheToken()
    {
        // Act
        await Handler().HandleAsync(SignInCommands.Google());

        // Assert
        _bed.Limiter.Verify(x => x.TryAcquire(GoogleSignInCommandHandler.RateLimitScope, SignInCommands.GoogleSubject));
    }

    [UnitFact]
    public async Task GivenTooManyAttemptsForTheGoogleAccount_WhenSignedIn_ThenTheCallerIsAskedToWaitAndHeimdallIsNotAsked()
    {
        // Arrange
        _bed.Limiter.Setup(x => x.TryAcquire(GoogleSignInCommandHandler.RateLimitScope, SignInCommands.GoogleSubject))
            .Returns(false);

        // Act
        var output = await Handler().HandleAsync(SignInCommands.Google());

        // Assert
        Assert.Equal([IdentityMessages.TooManyAttempts], output.Errors);
        Assert.Equal(TimeSpan.FromMinutes(5), Assert.IsAssignableFrom<IRateLimitedOutput>(output).RetryAfter);
        HeimdallWasNotAsked();
    }

    public static TheoryData<string, string> UnreadableTokens() => new()
    {
        { "not a token at all", "not-a-token" },
        { "claims that are not base64url", "header.not*base64.signature" },
        { "claims that are not JSON", "aGVhZGVy.bm90IGpzb24.c2ln" },
        { "claims without a subject", SignInCommands.GoogleIdToken(subject: null) }
    };

    [UnitTheory]
    [MemberData(nameof(UnreadableTokens))]
    public async Task GivenATokenThatCannotBeGooglesIdToken_WhenSignedIn_ThenTheGoogleSignInFailedAndHeimdallIsNotAsked(
        string why, string token)
    {
        // Act
        var output = await Handler().HandleAsync(SignInCommands.Google(x => x.IdToken = token));

        // Assert
        Assert.True(output.Errors.SequenceEqual([IdentityMessages.GoogleSignInFailed]), why);
        HeimdallWasNotAsked();
        _bed.NothingWasCreated();
    }

    [UnitFact]
    public async Task GivenNothingAtAll_WhenSignedIn_ThenTheFailureAndTheMissingDeviceAreNamedAndHeimdallIsNotAsked()
    {
        // Act
        var output = await Handler().HandleAsync(new GoogleSignInCommand());

        // Assert
        Assert.Equal([IdentityMessages.GoogleSignInFailed, IdentityMessages.DeviceRequired], output.Errors);
        HeimdallWasNotAsked();
    }

    public static TheoryData<string, HeimdallResult<HeimdallAnswer<HeimdallSignIn>>, string> Refusals() => new()
    {
        { "AF-02: an invalid, expired or already used token", SignInTestBed.Refused(401, GoogleAuthenticationFailed), IdentityMessages.GoogleSignInFailed },
        { "AF-02: a deleted Google identity, answered alike", SignInTestBed.Refused(401), IdentityMessages.GoogleSignInFailed },
        { "AF-01: a new Google account without a code", SignInTestBed.Refused(403, RegistrationByInvitationOnly), IdentityMessages.InviteOnly },
        { "AF-01: a new Google account with a code that is not valid", SignInTestBed.Refused(400, InvitationCodeInvalid), IdentityMessages.InviteOnly },
        { "a Google account whose email Google has not verified", SignInTestBed.Refused(403, GoogleEmailNotVerified), IdentityMessages.GoogleEmailUnverified },
        { "an email that already has a password identity", SignInTestBed.Refused(409, "A person with this email already exists."), IdentityMessages.GoogleEmailHasPassword }
    };

    [UnitTheory]
    [MemberData(nameof(Refusals))]
    public async Task GivenHeimdallRefusesTheGoogleSignIn_WhenSignedIn_ThenTheRefusalIsAnsweredInMosaicsWordsAndNothingIsCreated(
        string why, HeimdallResult<HeimdallAnswer<HeimdallSignIn>> result, string expected)
    {
        // Arrange
        _bed.HeimdallSignsInWithGoogle(result);

        // Act
        var output = await Handler().HandleAsync(SignInCommands.Google());

        // Assert
        Assert.True(output.Errors.SequenceEqual([expected]), why);
        _bed.NothingWasCreated();
        _bed.NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenHeimdallRefusesForTooManyAttempts_WhenSignedIn_ThenTheCallerWaitsAsLongAsHeimdallSaid()
    {
        // Arrange
        _bed.HeimdallSignsInWithGoogle(
            HeimdallResult<HeimdallAnswer<HeimdallSignIn>>.Answer(429, null, TimeSpan.FromSeconds(42)));

        // Act
        var output = await Handler().HandleAsync(SignInCommands.Google());

        // Assert
        Assert.Equal([IdentityMessages.TooManyAttempts], output.Errors);
        Assert.Equal(TimeSpan.FromSeconds(42), Assert.IsAssignableFrom<IRateLimitedOutput>(output).RetryAfter);
    }

    public static TheoryData<string, HeimdallResult<HeimdallAnswer<HeimdallSignIn>>> UnexpectedSignIns() => new()
    {
        { "AF-04: unreachable", SignInTestBed.Failed(HeimdallFailure.Unavailable) },
        { "AF-04: outside its contract", SignInTestBed.Failed(HeimdallFailure.UnexpectedResponse) },
        { "Google sign-in turned off for Mosaic's scope", SignInTestBed.Refused(403, GoogleSignInUnavailable) },
        { "the scope not accepting new accounts", SignInTestBed.Refused(403, ScopeNotAcceptingAccounts) },
        { "a 403 without a reason", SignInTestBed.Refused(403) },
        { "a 400 without a reason", SignInTestBed.Refused(400) },
        { "a 200 without a body", HeimdallResult<HeimdallAnswer<HeimdallSignIn>>.Answer(200, null) },
        { "a 200 without a token", SignInTestBed.SignedIn(null) },
        { "a challenge, which Google identities never get", SignInTestBed.Challenged("challenge", "App") },
        { "a 201", HeimdallResult<HeimdallAnswer<HeimdallSignIn>>.Answer(201, null) }
    };

    [UnitTheory]
    [MemberData(nameof(UnexpectedSignIns))]
    public async Task GivenHeimdallUnavailableOrUnexpected_WhenSignedIn_ThenSignInIsUnavailableAndHeimdallsTextIsNotPassedOn(
        string why, HeimdallResult<HeimdallAnswer<HeimdallSignIn>> result)
    {
        // Arrange
        _bed.HeimdallSignsInWithGoogle(result);

        // Act
        var output = await Handler().HandleAsync(SignInCommands.Google());

        // Assert
        Assert.True(output.Errors.SequenceEqual([IdentityMessages.SignInUnavailable]), why);
        Assert.Contains(_bed.Logs.Entries, entry => entry.Level == LogLevel.Warning);
        _bed.NothingWasCreated();
        _bed.NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenAGoogleIdentityWhoseProcessingIsRestricted_WhenSignedIn_ThenSignInIsUnavailable()
    {
        // Arrange
        _bed.HeimdallSignsInWithGoogle(SignInTestBed.SignedIn(SignInTestBed.HeimdallToken, restricted: true));

        // Act
        var output = await Handler().HandleAsync(SignInCommands.Google());

        // Assert
        Assert.Equal([IdentityMessages.SignInUnavailable], output.Errors);
        _bed.NothingWasCreated();
    }

    [UnitFact]
    public async Task GivenATokenOfSomeoneOutsideMosaicsScope_WhenSignedIn_ThenTheGoogleSignInFailed()
    {
        // Arrange
        _bed.TokenReads(HeimdallTokenReading.OutsideScope);

        // Act
        var output = await Handler().HandleAsync(SignInCommands.Google());

        // Assert
        Assert.Equal([IdentityMessages.GoogleSignInFailed], output.Errors);
        _bed.NothingWasCreated();
    }

    [UnitFact]
    public async Task GivenATokenThatCannotBeTrusted_WhenSignedIn_ThenSignInIsUnavailable()
    {
        // Arrange
        _bed.TokenReads(HeimdallTokenReading.Untrusted);

        // Act
        var output = await Handler().HandleAsync(SignInCommands.Google());

        // Assert
        Assert.Equal([IdentityMessages.SignInUnavailable], output.Errors);
        _bed.NothingWasCreated();
    }
}
