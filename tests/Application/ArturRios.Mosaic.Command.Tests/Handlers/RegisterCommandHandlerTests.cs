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
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Logging;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Handlers;

public class RegisterCommandHandlerTests
{
    private const string HeimdallToken = "heimdall.token.value";

    private static readonly DateTimeOffset s_now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid s_person = Guid.Parse("0f8e2b6a-3c1d-4e5f-8a9b-1c2d3e4f5a6b");
    private static readonly RenewalToken s_renewal = new("renewal-token-value", [7, 7, 7], s_now.AddDays(30));
    private static readonly AccessToken s_access = new("access-token-value", s_now.AddMinutes(15));

    private readonly Mock<IHeimdallClient> _heimdall = new(MockBehavior.Strict);
    private readonly Mock<IHeimdallTokenReader> _tokens = new(MockBehavior.Strict);
    private readonly Mock<IAccessTokenIssuer> _accessTokens = new();
    private readonly Mock<IRenewalTokenIssuer> _renewalTokens = new();
    private readonly Mock<ITargetRateLimiter> _limiter = new();
    private readonly AsyncFakeRepository<Account, long> _accounts = new();
    private readonly AsyncFakeRepository<Device, long> _devices = new();
    private readonly RecordingLoggerProvider _logs = new();

    public RegisterCommandHandlerTests()
    {
        _limiter.Setup(x => x.TryAcquire(It.IsAny<string>(), It.IsAny<string>())).Returns(true);
        _limiter.Setup(x => x.Window).Returns(TimeSpan.FromMinutes(5));
        _renewalTokens.Setup(x => x.Issue()).Returns(s_renewal);
        _accessTokens.Setup(x => x.Issue(It.IsAny<DeviceSessionIdentity>())).Returns(s_access);
        HeimdallRegisters(Registered(s_person));
        HeimdallSignsIn(SignedIn(HeimdallToken));
        _tokens.Setup(x => x.ReadAsync(HeimdallToken, It.IsAny<CancellationToken>()))
            .ReturnsAsync(HeimdallTokenReading.Trusted(new HeimdallIdentity(s_person, HeimdallRole.User)));
        _heimdall.Setup(x => x.ReadOwnProfileAsync(HeimdallToken, HeimdallIdentityKind.Person, s_person,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(HeimdallResult<HeimdallAnswer<HeimdallProfile>>.Answer(200,
                new HeimdallAnswer<HeimdallProfile>(new HeimdallProfile("Ada Lovelace", "ada@example.com"))));
    }

    private RegisterCommandHandler Handler(
        ArturRios.Data.Relational.Core.Interfaces.IAsyncRepository<Account, long>? accounts = null,
        ArturRios.Data.Relational.Core.Interfaces.IAsyncRepository<Device, long>? devices = null) =>
        new(_heimdall.Object, _tokens.Object,
            new DeviceSignIn(_tokens.Object, _heimdall.Object, accounts ?? _accounts, devices ?? _devices,
                new AsyncFakeRepository<VaultEnvelope, long>(), _renewalTokens.Object,
                _accessTokens.Object, new FakeTimeProvider(s_now), new LoggerFactory([_logs]).CreateLogger<DeviceSignIn>()),
            _limiter.Object, new LoggerFactory([_logs]).CreateLogger<RegisterCommandHandler>());

    private void HeimdallRegisters(HeimdallResult<HeimdallAnswer<HeimdallRegistration>> result) =>
        _heimdall.Setup(x => x.RegisterAsync(It.IsAny<HeimdallRegistrationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

    private void HeimdallSignsIn(HeimdallResult<HeimdallAnswer<HeimdallSignIn>> result) =>
        _heimdall.Setup(x => x.SignInAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

    private static HeimdallResult<HeimdallAnswer<HeimdallRegistration>> Registered(Guid? person) =>
        HeimdallResult<HeimdallAnswer<HeimdallRegistration>>.Answer(201,
            new HeimdallAnswer<HeimdallRegistration>(new HeimdallRegistration(person)));

    private static HeimdallResult<HeimdallAnswer<HeimdallRegistration>> Refused(int status, params string[] errors) =>
        HeimdallResult<HeimdallAnswer<HeimdallRegistration>>.Answer(status,
            new HeimdallAnswer<HeimdallRegistration>(null, errors));

    private static HeimdallResult<HeimdallAnswer<HeimdallSignIn>> SignedIn(string? token, bool twoFactor = false,
        bool restricted = false, int status = 200) =>
        HeimdallResult<HeimdallAnswer<HeimdallSignIn>>.Answer(status,
            new HeimdallAnswer<HeimdallSignIn>(new HeimdallSignIn(token, twoFactor, restricted)));

    private void NothingWasCreated()
    {
        Assert.Empty(_accounts.Query());
        Assert.Empty(_devices.Query());
    }

    private void NothingSecretWasLogged()
    {
        foreach (var entry in _logs.Entries)
        {
            var text = entry.ToString();
            Assert.DoesNotContain(RegisterCommands.Password, text);
            Assert.DoesNotContain(RegisterCommands.Code, text);
            Assert.DoesNotContain("ada@example.com", text);
            Assert.DoesNotContain("Ada Lovelace", text);
            Assert.DoesNotContain(HeimdallToken, text);
            Assert.DoesNotContain(s_renewal.Token, text);
            Assert.DoesNotContain(s_access.Token, text);
            Assert.DoesNotContain(RegisterCommands.EncryptionKey, text);
        }
    }

    [UnitFact]
    public async Task GivenAValidRegistration_WhenHandled_ThenTheAccountKeepsTheNameAndEmailHeimdallHolds()
    {
        // Act
        var output = await Handler().HandleAsync(RegisterCommands.Valid());

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        var account = Assert.Single(_accounts.Query());
        Assert.Equal("Ada Lovelace", account.Name);
        Assert.Equal("ada@example.com", account.Email);
        NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenAValidRegistration_WhenHandled_ThenTheAccountAndTheSignedInDeviceAreCreatedAndASessionIsReturned()
    {
        // Act
        var output = await Handler().HandleAsync(RegisterCommands.Valid());

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([IdentityMessages.Registered], output.Messages);
        var account = Assert.Single(_accounts.Query());
        Assert.Equal(s_person, account.HeimdallIdentityId);
        Assert.Equal(s_now, account.CreatedAt);
        var device = Assert.Single(account.Devices);
        Assert.Equal("Ada's laptop", device.Name);
        Assert.Equal(DevicePlatform.Linux, device.Platform);
        Assert.Equal(DeviceClient.App, device.Client);
        Assert.Equal(DeviceKind.Full, device.Kind);
        Assert.Equal(Convert.FromBase64String(RegisterCommands.EncryptionKey), device.EncryptionPublicKey);
        Assert.Equal(Convert.FromBase64String(RegisterCommands.SigningKey), device.SigningPublicKey);
        Assert.Equal(s_renewal.Hash, device.Session.RenewalTokenHash);
        Assert.Equal(s_renewal.ExpiresAt, device.Session.RenewalExpiresAt);

        var session = output.Data!;
        Assert.Equal(account.PublicId, session.AccountId);
        Assert.Equal(device.PublicId, session.DeviceId);
        Assert.Equal(s_access.Token, session.AccessToken);
        Assert.Equal(s_access.ExpiresAt, session.AccessTokenExpiresAt);
        Assert.Equal(s_renewal.Token, session.RenewalToken);
        Assert.Equal(s_renewal.ExpiresAt, session.RenewalTokenExpiresAt);
        _accessTokens.Verify(x => x.Issue(new DeviceSessionIdentity(account.PublicId, device.PublicId, DeviceKind.Full)));
        NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenAValidRegistration_WhenHandled_ThenHeimdallIsGivenTheTrimmedFieldsAndTheSameCredentialsSignIn()
    {
        // Arrange
        var command = RegisterCommands.Valid(x =>
        {
            x.Name = "  Ada Lovelace ";
            x.Email = " ada@example.com ";
            x.InvitationCode = " ABCD-EFGH-IJKL ";
        });

        // Act
        await Handler().HandleAsync(command);

        // Assert
        _heimdall.Verify(x => x.RegisterAsync(
            new HeimdallRegistrationRequest("Ada Lovelace", "ada@example.com", RegisterCommands.Password, RegisterCommands.Code),
            It.IsAny<CancellationToken>()));
        _heimdall.Verify(x => x.SignInAsync("ada@example.com", RegisterCommands.Password, It.IsAny<CancellationToken>()));
    }

    [UnitFact]
    public async Task GivenTheIdentityAlreadyHasAnAccount_WhenHandled_ThenTheDeviceJoinsThatAccount()
    {
        // Arrange
        var existing = Account.Open(s_person, s_now.AddDays(-1));
        await _accounts.CreateAsync(existing);

        // Act
        var output = await Handler().HandleAsync(RegisterCommands.Valid());

        // Assert
        Assert.True(output.Success);
        Assert.Same(existing, Assert.Single(_accounts.Query()));
        var device = Assert.Single(_devices.Query());
        Assert.Same(existing, device.Account);
        Assert.Equal(existing.PublicId, output.Data!.AccountId);
    }

    [UnitFact]
    public async Task GivenAnInvalidRegistration_WhenHandled_ThenItsErrorsAreAnsweredAndHeimdallIsNotAsked()
    {
        // Act
        var output = await Handler().HandleAsync(RegisterCommands.Valid(x => x.Password = "short"));

        // Assert
        Assert.Equal([IdentityMessages.PasswordTooShort], output.Errors);
        _heimdall.Verify(x => x.RegisterAsync(It.IsAny<HeimdallRegistrationRequest>(), It.IsAny<CancellationToken>()),
            Times.Never);
        NothingWasCreated();
    }

    [UnitFact]
    public async Task GivenTooManyAttemptsForTheAddress_WhenHandled_ThenTheCallerIsAskedToWaitAndHeimdallIsNotAsked()
    {
        // Arrange
        _limiter.Setup(x => x.TryAcquire(RegisterCommandHandler.RateLimitScope, "ada@example.com")).Returns(false);

        // Act
        var output = await Handler().HandleAsync(RegisterCommands.Valid(x => x.Email = "ADA@example.com"));

        // Assert
        Assert.Equal([IdentityMessages.TooManyAttempts], output.Errors);
        Assert.Equal(TimeSpan.FromMinutes(5), Assert.IsAssignableFrom<IRateLimitedOutput>(output).RetryAfter);
        _heimdall.Verify(x => x.RegisterAsync(It.IsAny<HeimdallRegistrationRequest>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [UnitFact]
    public async Task GivenACodeHeimdallRefuses_WhenHandled_ThenTheInvitationCannotBeUsedAndNothingIsCreated()
    {
        // Arrange
        HeimdallRegisters(Refused(400, "This invitation code is not valid."));

        // Act
        var output = await Handler().HandleAsync(RegisterCommands.Valid());

        // Assert
        Assert.Equal([IdentityMessages.InvitationUnusable], output.Errors);
        NothingWasCreated();
    }

    [UnitFact]
    public async Task GivenFieldsHeimdallRefuses_WhenHandled_ThenTheyAreNamedInMosaicsWordsAndNothingIsCreated()
    {
        // Arrange
        HeimdallRegisters(Refused(400, "Name is required.", "Name must be at most 200 characters.",
            "Email is required.", "Email is not valid.", "Email must be at most 256 characters.",
            "Password is required.", "Password must be at least 8 characters."));

        // Act
        var output = await Handler().HandleAsync(RegisterCommands.Valid());

        // Assert
        Assert.Equal(
        [
            IdentityMessages.NameRequired, IdentityMessages.NameTooLong, IdentityMessages.EmailRequired,
            IdentityMessages.EmailInvalid, IdentityMessages.EmailTooLong, IdentityMessages.PasswordRequired,
            IdentityMessages.PasswordTooShort
        ], output.Errors);
        NothingWasCreated();
    }

    [UnitFact]
    public async Task GivenAnAddressThatAlreadyHasAnAccount_WhenHandled_ThenTheVisitorIsToldToSignInAndNothingIsCreated()
    {
        // Arrange
        HeimdallRegisters(Refused(409, "This address already has an account. Sign in instead."));

        // Act
        var output = await Handler().HandleAsync(RegisterCommands.Valid());

        // Assert
        Assert.Equal([IdentityMessages.AlreadyRegistered], output.Errors);
        NothingWasCreated();
    }

    [UnitFact]
    public async Task GivenHeimdallRefusesForTooManyAttempts_WhenHandled_ThenTheCallerWaitsAsLongAsHeimdallSaid()
    {
        // Arrange
        HeimdallRegisters(HeimdallResult<HeimdallAnswer<HeimdallRegistration>>.Answer(429, null, TimeSpan.FromSeconds(30)));

        // Act
        var output = await Handler().HandleAsync(RegisterCommands.Valid());

        // Assert
        Assert.Equal([IdentityMessages.TooManyAttempts], output.Errors);
        Assert.Equal(TimeSpan.FromSeconds(30), Assert.IsAssignableFrom<IRateLimitedOutput>(output).RetryAfter);
        NothingWasCreated();
    }

    public static TheoryData<string, HeimdallResult<HeimdallAnswer<HeimdallRegistration>>> UnexpectedRegistrations() => new()
    {
        { "unreachable", HeimdallResult<HeimdallAnswer<HeimdallRegistration>>.Failed(HeimdallFailure.Unavailable) },
        { "outside its contract", HeimdallResult<HeimdallAnswer<HeimdallRegistration>>.Failed(HeimdallFailure.UnexpectedResponse) },
        { "registration closed", Refused(403, "Registration is not available.") },
        { "a 400 with an unknown error", Refused(400, "Something Mosaic does not know.") },
        { "a 400 with a known and an unknown error", Refused(400, "Name is required.", "Something else.") },
        { "a 400 without errors", Refused(400) },
        { "a 202 as without a code", HeimdallResult<HeimdallAnswer<HeimdallRegistration>>.Answer(202, null) },
        { "a 201 without a body", HeimdallResult<HeimdallAnswer<HeimdallRegistration>>.Answer(201, null) },
        { "a 401", Refused(401, "Invalid credentials.") }
    };

    [UnitTheory]
    [MemberData(nameof(UnexpectedRegistrations))]
    public async Task GivenHeimdallUnavailableOrUnexpectedOnRegistration_WhenHandled_ThenRegistrationIsUnavailable(
        string why, HeimdallResult<HeimdallAnswer<HeimdallRegistration>> result)
    {
        // Arrange
        HeimdallRegisters(result);

        // Act
        var output = await Handler().HandleAsync(RegisterCommands.Valid());

        // Assert
        Assert.True(output.Errors.SequenceEqual([IdentityMessages.RegistrationUnavailable]), why);
        NothingWasCreated();
        _heimdall.Verify(x => x.SignInAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        NothingSecretWasLogged();
    }

    public static TheoryData<string, HeimdallResult<HeimdallAnswer<HeimdallSignIn>>> FailedSignIns() => new()
    {
        { "unreachable", HeimdallResult<HeimdallAnswer<HeimdallSignIn>>.Failed(HeimdallFailure.Unavailable) },
        { "credentials refused", HeimdallResult<HeimdallAnswer<HeimdallSignIn>>.Answer(401, new HeimdallAnswer<HeimdallSignIn>(null, ["Invalid credentials."])) },
        { "no token", SignedIn(null) },
        { "a two-factor challenge", SignedIn(HeimdallToken, twoFactor: true) },
        { "restricted processing", SignedIn(HeimdallToken, restricted: true) },
        { "a 200 without a body", HeimdallResult<HeimdallAnswer<HeimdallSignIn>>.Answer(200, null) }
    };

    [UnitTheory]
    [MemberData(nameof(FailedSignIns))]
    public async Task GivenTheSignInAfterRegistrationFails_WhenHandled_ThenRegistrationIsUnavailableAndNothingIsCreated(
        string why, HeimdallResult<HeimdallAnswer<HeimdallSignIn>> result)
    {
        // Arrange
        HeimdallSignsIn(result);

        // Act
        var output = await Handler().HandleAsync(RegisterCommands.Valid());

        // Assert
        Assert.True(output.Errors.SequenceEqual([IdentityMessages.RegistrationUnavailable]), why);
        NothingWasCreated();
        NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenHeimdallRefusesTheSignInForTooManyAttempts_WhenHandled_ThenTheCallerIsAskedToWait()
    {
        // Arrange
        HeimdallSignsIn(HeimdallResult<HeimdallAnswer<HeimdallSignIn>>.Answer(429, null, TimeSpan.FromSeconds(9)));

        // Act
        var output = await Handler().HandleAsync(RegisterCommands.Valid());

        // Assert
        Assert.Equal([IdentityMessages.TooManyAttempts], output.Errors);
        Assert.Equal(TimeSpan.FromSeconds(9), Assert.IsAssignableFrom<IRateLimitedOutput>(output).RetryAfter);
    }

    [UnitFact]
    public async Task GivenATokenThatCannotBeTrusted_WhenHandled_ThenRegistrationIsUnavailableAndNothingIsCreated()
    {
        // Arrange
        _tokens.Setup(x => x.ReadAsync(HeimdallToken, It.IsAny<CancellationToken>()))
            .ReturnsAsync(HeimdallTokenReading.Untrusted);

        // Act
        var output = await Handler().HandleAsync(RegisterCommands.Valid());

        // Assert
        Assert.Equal([IdentityMessages.RegistrationUnavailable], output.Errors);
        NothingWasCreated();
    }

    [UnitFact]
    public async Task GivenATokenOfAnIdentityOutsideMosaicsScope_WhenHandled_ThenRegistrationIsUnavailableAndNothingIsCreated()
    {
        // Arrange
        _tokens.Setup(x => x.ReadAsync(HeimdallToken, It.IsAny<CancellationToken>()))
            .ReturnsAsync(HeimdallTokenReading.OutsideScope);

        // Act
        var output = await Handler().HandleAsync(RegisterCommands.Valid());

        // Assert
        Assert.Equal([IdentityMessages.RegistrationUnavailable], output.Errors);
        NothingWasCreated();
    }

    [UnitFact]
    public async Task GivenATokenOfAnotherIdentityThanTheOneRegistered_WhenHandled_ThenRegistrationIsUnavailable()
    {
        // Arrange
        _tokens.Setup(x => x.ReadAsync(HeimdallToken, It.IsAny<CancellationToken>()))
            .ReturnsAsync(HeimdallTokenReading.Trusted(new HeimdallIdentity(Guid.NewGuid(), HeimdallRole.User)));

        // Act
        var output = await Handler().HandleAsync(RegisterCommands.Valid());

        // Assert
        Assert.Equal([IdentityMessages.RegistrationUnavailable], output.Errors);
        NothingWasCreated();
    }

    [UnitFact]
    public async Task GivenARegistrationThatDoesNotNameTheNewIdentity_WhenHandled_ThenTheSignedInIdentityIsUsed()
    {
        // Arrange
        HeimdallRegisters(Registered(null));

        // Act
        var output = await Handler().HandleAsync(RegisterCommands.Valid());

        // Assert
        Assert.True(output.Success);
        Assert.Equal(s_person, Assert.Single(_accounts.Query()).HeimdallIdentityId);
    }

    [UnitFact]
    public async Task GivenTheAccountCannotBeSaved_WhenHandled_ThenRegistrationIsUnavailable()
    {
        // Arrange
        var accounts = new Mock<ArturRios.Data.Relational.Core.Interfaces.IAsyncRepository<Account, long>>();
        accounts.Setup(x => x.Query()).Returns(_accounts.Query());
        accounts.Setup(x => x.CreateAsync(It.IsAny<Account>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ArturRios.Output.DataOutput<long>.New.WithError("Unique violation."));
        var handler = Handler(accounts: accounts.Object);

        // Act
        var output = await handler.HandleAsync(RegisterCommands.Valid());

        // Assert
        Assert.Equal([IdentityMessages.RegistrationUnavailable], output.Errors);
        Assert.Contains(_logs.Entries, entry => entry.Level == LogLevel.Error);
        NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenTheDeviceCannotBeSavedOnAnExistingAccount_WhenHandled_ThenRegistrationIsUnavailable()
    {
        // Arrange
        await _accounts.CreateAsync(Account.Open(s_person, s_now));
        var devices = new Mock<ArturRios.Data.Relational.Core.Interfaces.IAsyncRepository<Device, long>>();
        devices.Setup(x => x.CreateAsync(It.IsAny<Device>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ArturRios.Output.DataOutput<long>.New.WithError("Unique violation."));
        var handler = Handler(devices: devices.Object);

        // Act
        var output = await handler.HandleAsync(RegisterCommands.Valid());

        // Assert
        Assert.Equal([IdentityMessages.RegistrationUnavailable], output.Errors);
    }
}
