using ArturRios.Mosaic.Command.Sessions;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Mosaic.Shared.Security;
using ArturRios.Util.Test.Logging;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Support;

/// <summary>
///     What the sign-in handlers stand on, faked: Heimdall and its tokens, the repositories, the token issuers, the
///     rate limiter, the clock and a log that records every entry. By default Heimdall signs Ada in without a
///     challenge and her token is a User's of Mosaic's scope.
/// </summary>
public sealed class SignInTestBed
{
    public const string HeimdallToken = "heimdall.token.value";

    public static readonly DateTimeOffset Now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
    public static readonly Guid Person = Guid.Parse("6a1d2c3b-4e5f-4a6b-8c7d-9e0f1a2b3c4d");
    public static readonly RenewalToken Renewal = new("renewal-token-value", [9, 9, 9], Now.AddDays(30));
    public static readonly AccessToken Access = new("access-token-value", Now.AddMinutes(15));

    /// <summary>The name and email Heimdall holds for Ada: personal data, which no log may hold.</summary>
    public static readonly HeimdallProfile Profile = new("Ada Lovelace", "ada.lovelace@example.org", true);

    public SignInTestBed()
    {
        Limiter.Setup(x => x.TryAcquire(It.IsAny<string>(), It.IsAny<string>())).Returns(true);
        Limiter.Setup(x => x.Window).Returns(TimeSpan.FromMinutes(5));
        Limiter.Setup(x => x.WindowOf(It.IsAny<string>())).Returns(TimeSpan.FromMinutes(1));
        RenewalTokens.Setup(x => x.Issue()).Returns(Renewal);
        AccessTokens.Setup(x => x.Issue(It.IsAny<DeviceSessionIdentity>())).Returns(Access);
        HeimdallSignsIn(SignedIn(HeimdallToken));
        HeimdallSignsInAsAdmin(SignedIn(HeimdallToken));
        HeimdallVerifies(SignedIn(HeimdallToken));
        HeimdallSignsInWithGoogle(SignedIn(HeimdallToken));
        TokenReads(HeimdallTokenReading.Trusted(new HeimdallIdentity(Person, HeimdallRole.User)));
        HeimdallReadsProfile(ProfileRead(Profile));
    }

    public Mock<IHeimdallClient> Heimdall { get; } = new(MockBehavior.Strict);
    public Mock<IHeimdallTokenReader> Tokens { get; } = new(MockBehavior.Strict);
    public Mock<IAccessTokenIssuer> AccessTokens { get; } = new();
    public Mock<IRenewalTokenIssuer> RenewalTokens { get; } = new();
    public Mock<ITargetRateLimiter> Limiter { get; } = new();
    public AsyncFakeRepository<Account, long> Accounts { get; } = new();
    public AsyncFakeRepository<Device, long> Devices { get; } = new();
    public AsyncFakeRepository<VaultEnvelope, long> Envelopes { get; } = new();
    public RecordingLoggerProvider Logs { get; } = new();
    public FakeTimeProvider Clock { get; } = new(Now);

    public ILogger<T> Logger<T>() => new LoggerFactory([Logs]).CreateLogger<T>();

    public DeviceSignIn DeviceSignIn(
        ArturRios.Data.Relational.Core.Interfaces.IAsyncRepository<Account, long>? accounts = null,
        ArturRios.Data.Relational.Core.Interfaces.IAsyncRepository<Device, long>? devices = null) =>
        new(Tokens.Object, Heimdall.Object, accounts ?? Accounts, devices ?? Devices, Envelopes,
            RenewalTokens.Object, AccessTokens.Object, Clock,
            Logger<DeviceSignIn>());

    public void HeimdallSignsIn(HeimdallResult<HeimdallAnswer<HeimdallSignIn>> result) =>
        Heimdall.Setup(x => x.SignInAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

    public void HeimdallSignsInAsAdmin(HeimdallResult<HeimdallAnswer<HeimdallSignIn>> result) =>
        Heimdall.Setup(x => x.SignInAdminAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

    public void HeimdallVerifies(HeimdallResult<HeimdallAnswer<HeimdallSignIn>> result) =>
        Heimdall.Setup(x => x.VerifyTwoFactorAsync(It.IsAny<HeimdallTwoFactorRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

    public void HeimdallSignsInWithGoogle(HeimdallResult<HeimdallAnswer<HeimdallSignIn>> result) =>
        Heimdall.Setup(x => x.GoogleSignInAsync(It.IsAny<HeimdallGoogleSignInRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

    public void HeimdallReadsProfile(HeimdallResult<HeimdallAnswer<HeimdallProfile>> result) =>
        Heimdall.Setup(x => x.ReadOwnProfileAsync(It.IsAny<string>(), It.IsAny<HeimdallIdentityKind>(), It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

    public static HeimdallResult<HeimdallAnswer<HeimdallProfile>> ProfileRead(HeimdallProfile? profile, int status = 200) =>
        HeimdallResult<HeimdallAnswer<HeimdallProfile>>.Answer(status, new HeimdallAnswer<HeimdallProfile>(profile));

    public void TokenReads(HeimdallTokenReading reading) =>
        Tokens.Setup(x => x.ReadAsync(HeimdallToken, It.IsAny<CancellationToken>())).ReturnsAsync(reading);

    public static HeimdallResult<HeimdallAnswer<HeimdallSignIn>> SignedIn(string? token, bool restricted = false) =>
        HeimdallResult<HeimdallAnswer<HeimdallSignIn>>.Answer(200,
            new HeimdallAnswer<HeimdallSignIn>(new HeimdallSignIn(token, false, restricted)));

    public static HeimdallResult<HeimdallAnswer<HeimdallSignIn>> Challenged(string? challengeToken,
        params string[] methods) =>
        HeimdallResult<HeimdallAnswer<HeimdallSignIn>>.Answer(200,
            new HeimdallAnswer<HeimdallSignIn>(new HeimdallSignIn(null, true, false, challengeToken, methods)));

    public static HeimdallResult<HeimdallAnswer<HeimdallSignIn>> Refused(int status, params string[] errors) =>
        HeimdallResult<HeimdallAnswer<HeimdallSignIn>>.Answer(status, new HeimdallAnswer<HeimdallSignIn>(null, errors));

    public static HeimdallResult<HeimdallAnswer<HeimdallSignIn>> Failed(HeimdallFailure failure) =>
        HeimdallResult<HeimdallAnswer<HeimdallSignIn>>.Failed(failure);

    public void NothingWasCreated()
    {
        Assert.Empty(Accounts.Query());
        Assert.Empty(Devices.Query());
    }

    /// <summary>No entry of the log holds anything the caller typed or any token or key (NFR-10).</summary>
    public void NothingSecretWasLogged()
    {
        foreach (var entry in Logs.Entries)
        {
            var text = entry.ToString();

            foreach (var secret in new[]
                     {
                         SignInCommands.Email, SignInCommands.Password, SignInCommands.ChallengeToken,
                         SignInCommands.Code, SignInCommands.RecoveryCode, SignInCommands.GoogleIdToken(),
                         SignInCommands.GoogleSubject, SignInCommands.Nonce, SignInCommands.InvitationCode,
                         HeimdallToken, Renewal.Token, Access.Token,
                         RegisterCommands.EncryptionKey, Person.ToString(), Profile.Name!, Profile.Email!
                     })
            {
                Assert.DoesNotContain(secret, text);
            }
        }
    }
}
