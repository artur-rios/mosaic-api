using System.Net;
using System.Security.Cryptography;
using ArturRios.Jwt;
using ArturRios.Mosaic.Infrastructure.Heimdall;
using ArturRios.Mosaic.Infrastructure.Tests.Support;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Logging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace ArturRios.Mosaic.Infrastructure.Tests.Heimdall;

/// <summary>
///     Heimdall's side is played by the tests: ES256 tokens signed with a key of their own, whose public half the
///     stub answers at the JWKS address, as Heimdall publishes it.
/// </summary>
public sealed class HeimdallTokenReaderTests : IDisposable
{
    private static readonly Guid s_scope = Guid.Parse(TestSettings.ScopeId);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero));
    private readonly ECDsa _ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly JwtKey _key;
    private readonly RecordingLoggerProvider _logs = new();
    private readonly HeimdallOptions _options = new()
    {
        ScopeId = s_scope,
        JwksUrl = new Uri(TestSettings.JwksUrl),
        TokenIssuer = TestSettings.HeimdallIssuer,
        TokenAudience = TestSettings.HeimdallAudience
    };

    private Func<HttpResponseMessage> _jwksAnswer;
    private int _jwksRequests;

    public HeimdallTokenReaderTests()
    {
        _key = JwtKey.FromEcPrivateKeyPem(_ec.ExportPkcs8PrivateKeyPem());
        _jwksAnswer = () => Json(JwksDocument.From([_key.ToPublicKey()]));
    }

    public void Dispose() => _ec.Dispose();

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };

    private HeimdallTokenReader Reader()
    {
        var handler = new StubHandler((request, _) =>
        {
            Interlocked.Increment(ref _jwksRequests);
            Assert.Equal(new Uri(TestSettings.JwksUrl), request.RequestUri);
            return Task.FromResult(_jwksAnswer());
        });
        var jwks = new HeimdallJwks(new StubHttpClientFactory(handler), _options, _clock,
            new LoggerFactory([_logs]).CreateLogger<HeimdallJwks>());

        return new HeimdallTokenReader(jwks, _options, new JwtHandler(_clock));
    }

    private string Sign(Dictionary<string, string> claims, string? issuer = null, string? audience = null,
        JwtKey? key = null, double seconds = 3600)
    {
        var signing = key ?? _key;

        return new JwtHandler(_clock).CreateToken(new JwtConfiguration(seconds, issuer ?? TestSettings.HeimdallIssuer,
            audience ?? TestSettings.HeimdallAudience, string.Empty, claims)
        {
            Algorithm = JwtAlgorithms.ES256,
            Keys = [signing],
            SigningKeyId = signing.Id
        });
    }

    private static Dictionary<string, string> User(Guid id, Guid? scope = null) => new()
    {
        ["id"] = id.ToString(),
        ["role"] = "3",
        ["scopeId"] = (scope ?? s_scope).ToString(),
        ["name"] = "Ada"
    };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [UnitFact]
    public async Task GivenAUsersTokenOfMosaicsScope_WhenRead_ThenItSpeaksForThatIdentity()
    {
        // Arrange
        var id = Guid.NewGuid();
        var token = Sign(User(id));

        // Act
        var reading = await Reader().ReadAsync(token, Token);

        // Assert
        Assert.Equal(HeimdallTokenReading.Trusted(new HeimdallIdentity(id, HeimdallRole.User)), reading);
    }

    [UnitFact]
    public async Task GivenAScopeAdminOwningMosaicsScope_WhenRead_ThenItSpeaksForTheOwner()
    {
        // Arrange
        var id = Guid.NewGuid();
        var token = Sign(new Dictionary<string, string>
        {
            ["id"] = id.ToString(),
            ["role"] = "2",
            ["ownedScopeIds"] = $"{Guid.NewGuid()},{s_scope}"
        });

        // Act
        var reading = await Reader().ReadAsync(token, Token);

        // Assert
        Assert.Equal(HeimdallTokenReading.Trusted(new HeimdallIdentity(id, HeimdallRole.ScopeAdmin)), reading);
    }

    public static TheoryData<string, Dictionary<string, string>> OtherScopesClaims()
    {
        var id = Guid.NewGuid().ToString();
        var scope = s_scope.ToString();

        return new TheoryData<string, Dictionary<string, string>>
        {
            { "another scope's User", new() { ["id"] = id, ["role"] = "3", ["scopeId"] = Guid.NewGuid().ToString() } },
            { "a User with no scope", new() { ["id"] = id, ["role"] = "3" } },
            { "a Scope Admin of other scopes", new() { ["id"] = id, ["role"] = "2", ["ownedScopeIds"] = Guid.NewGuid().ToString() } },
            { "a System Admin", new() { ["id"] = id, ["role"] = "1" } },
            { "an unknown role", new() { ["id"] = id, ["role"] = "7", ["scopeId"] = scope } },
            { "a role that is not a number", new() { ["id"] = id, ["role"] = "User", ["scopeId"] = scope } }
        };
    }

    [UnitTheory]
    [MemberData(nameof(OtherScopesClaims))]
    public async Task GivenAGenuineTokenOfAnIdentityOutsideMosaicsScope_WhenRead_ThenItIsOutsideTheScope(string why,
        Dictionary<string, string> claims)
    {
        // Arrange
        var token = Sign(claims);

        // Act
        var reading = await Reader().ReadAsync(token, Token);

        // Assert
        Assert.True(reading == HeimdallTokenReading.OutsideScope, why);
        Assert.Null(reading.Identity);
    }

    public static TheoryData<string, Dictionary<string, string>> UntrustedClaims()
    {
        var id = Guid.NewGuid().ToString();
        var scope = s_scope.ToString();

        return new TheoryData<string, Dictionary<string, string>>
        {
            { "no identity", new() { ["role"] = "3", ["scopeId"] = scope } },
            { "an identity that is not a UUID", new() { ["id"] = "42", ["role"] = "3", ["scopeId"] = scope } },
            { "a two-factor challenge", new() { ["id"] = id, ["role"] = "3", ["scopeId"] = scope, ["mfaPending"] = "true" } },
            { "a subject-rights-only token", new() { ["id"] = id, ["role"] = "3", ["scopeId"] = scope, ["subjectRightsOnly"] = "true" } }
        };
    }

    [UnitTheory]
    [MemberData(nameof(UntrustedClaims))]
    public async Task GivenATokenThatIsNotAFullIdentityToken_WhenRead_ThenItIsNotTrusted(string why,
        Dictionary<string, string> claims)
    {
        // Arrange
        var token = Sign(claims);

        // Act
        var reading = await Reader().ReadAsync(token, Token);

        // Assert
        Assert.True(reading == HeimdallTokenReading.Untrusted, why);
    }

    private const string SubjectRightsAudience = TestSettings.HeimdallAudience + ".subject-rights";

    /// <summary>The claims of the subject-rights-only token Heimdall issues a restricted identity: no scope.</summary>
    private static Dictionary<string, string> SubjectRights(Guid id, string role = "3", bool stamp = true)
    {
        var claims = new Dictionary<string, string>
        {
            ["id"] = id.ToString(),
            ["role"] = role,
            ["subjectRightsOnly"] = "true"
        };

        if (stamp)
        {
            claims["sst"] = Guid.NewGuid().ToString();
        }

        return claims;
    }

    [UnitFact]
    public async Task GivenAGenuineSubjectRightsOnlyToken_WhenReadAsAFullToken_ThenItIsNotTrusted()
    {
        // Arrange
        var token = Sign(SubjectRights(Guid.NewGuid()), audience: SubjectRightsAudience);

        // Act
        var reading = await Reader().ReadAsync(token, Token);

        // Assert
        Assert.Equal(HeimdallTokenReading.Untrusted, reading);
    }

    [UnitTheory]
    [InlineData("3", true, HeimdallRole.User)]
    [InlineData("2", true, HeimdallRole.ScopeAdmin)]
    [InlineData("3", false, HeimdallRole.User)]
    public async Task GivenAGenuineSubjectRightsOnlyToken_WhenReadAsOne_ThenItSpeaksForThatIdentity(string role,
        bool stamp, HeimdallRole expected)
    {
        // Arrange: a Google User's token carries no security stamp.
        var id = Guid.NewGuid();
        var token = Sign(SubjectRights(id, role, stamp), audience: SubjectRightsAudience);

        // Act
        var reading = await Reader().ReadSubjectRightsAsync(token, Token);

        // Assert
        Assert.Equal(HeimdallTokenReading.Trusted(new HeimdallIdentity(id, expected)), reading);
    }

    public static TheoryData<string, Dictionary<string, string>, string?> NotSubjectRightsTokens()
    {
        var id = Guid.NewGuid();
        var full = new Dictionary<string, string>
        {
            ["id"] = id.ToString(),
            ["role"] = "3",
            ["scopeId"] = s_scope.ToString()
        };

        return new TheoryData<string, Dictionary<string, string>, string?>
        {
            { "a full token", full, null },
            { "a full token under the subject-rights audience", full, SubjectRightsAudience },
            { "the claim under the full audience", SubjectRights(id), null },
            { "the claim under another audience", SubjectRights(id), "another.subject-rights" },
            {
                "the claim not true",
                new() { ["id"] = id.ToString(), ["role"] = "3", ["subjectRightsOnly"] = "false" },
                SubjectRightsAudience
            },
            {
                "a two-factor challenge's mark too",
                new() { ["id"] = id.ToString(), ["role"] = "3", ["subjectRightsOnly"] = "true", ["mfaPending"] = "true" },
                SubjectRightsAudience
            },
            {
                "a challenge under the challenge audience",
                new() { ["id"] = id.ToString(), ["role"] = "3", ["mfaPending"] = "true" },
                TestSettings.HeimdallAudience + ".2fa-challenge"
            },
            { "no identity", new() { ["role"] = "3", ["subjectRightsOnly"] = "true" }, SubjectRightsAudience },
            {
                "an identity that is not one",
                new() { ["id"] = "ada", ["role"] = "3", ["subjectRightsOnly"] = "true" },
                SubjectRightsAudience
            },
            {
                "a stamp that is not one",
                new() { ["id"] = id.ToString(), ["role"] = "3", ["subjectRightsOnly"] = "true", ["sst"] = "stale" },
                SubjectRightsAudience
            },
            {
                "an application's token",
                new() { ["id"] = id.ToString(), ["role"] = "3", ["subjectRightsOnly"] = "true", ["tokenKind"] = "application" },
                SubjectRightsAudience
            }
        };
    }

    [UnitTheory]
    [MemberData(nameof(NotSubjectRightsTokens))]
    public async Task GivenATokenThatIsNotASubjectRightsOnlyOne_WhenReadAsOne_ThenItIsNotTrusted(string why,
        Dictionary<string, string> claims, string? audience)
    {
        // Arrange
        var token = Sign(claims, audience: audience);

        // Act
        var reading = await Reader().ReadSubjectRightsAsync(token, Token);

        // Assert
        Assert.True(reading == HeimdallTokenReading.Untrusted, why);
    }

    [UnitTheory]
    [InlineData("1")]
    [InlineData("4")]
    [InlineData("")]
    public async Task GivenASubjectRightsOnlyTokenOfARoleMosaicDoesNotServe_WhenReadAsOne_ThenItIsOutsideTheScope(
        string role)
    {
        // Arrange
        var token = Sign(SubjectRights(Guid.NewGuid(), role), audience: SubjectRightsAudience);

        // Act
        var reading = await Reader().ReadSubjectRightsAsync(token, Token);

        // Assert
        Assert.Equal(HeimdallTokenReading.OutsideScope, reading);
    }

    [UnitFact]
    public async Task GivenASubjectRightsOnlyTokenOfAnotherIssuer_WhenReadAsOne_ThenItIsNotTrusted()
    {
        // Arrange
        var token = Sign(SubjectRights(Guid.NewGuid()), issuer: "https://someone-else.example.com",
            audience: SubjectRightsAudience);

        // Act
        var reading = await Reader().ReadSubjectRightsAsync(token, Token);

        // Assert
        Assert.Equal(HeimdallTokenReading.Untrusted, reading);
    }

    [UnitFact]
    public async Task GivenAnExpiredSubjectRightsOnlyToken_WhenReadAsOne_ThenItIsNotTrusted()
    {
        // Arrange
        var token = Sign(SubjectRights(Guid.NewGuid()), audience: SubjectRightsAudience, seconds: 60);
        _clock.Advance(TimeSpan.FromMinutes(10));

        // Act
        var reading = await Reader().ReadSubjectRightsAsync(token, Token);

        // Assert
        Assert.Equal(HeimdallTokenReading.Untrusted, reading);
    }

    [UnitFact]
    public async Task GivenASubjectRightsOnlyTokenSignedByAKeyHeimdallDoesNotPublish_WhenReadAsOne_ThenItIsNotTrusted()
    {
        // Arrange
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var token = Sign(SubjectRights(Guid.NewGuid()), audience: SubjectRightsAudience,
            key: JwtKey.FromEcPrivateKeyPem(other.ExportPkcs8PrivateKeyPem()));

        // Act
        var reading = await Reader().ReadSubjectRightsAsync(token, Token);

        // Assert
        Assert.Equal(HeimdallTokenReading.Untrusted, reading);
    }

    [UnitTheory]
    [InlineData("")]
    [InlineData("not-a-token")]
    public async Task GivenSomethingThatIsNotAToken_WhenReadAsASubjectRightsOnlyOne_ThenItIsNotTrusted(string token)
    {
        // Act
        var reading = await Reader().ReadSubjectRightsAsync(token, Token);

        // Assert
        Assert.Equal(HeimdallTokenReading.Untrusted, reading);
        Assert.Equal(0, _jwksRequests);
    }

    [UnitFact]
    public async Task GivenAnotherIssuer_WhenRead_ThenItIsNotTrusted()
    {
        // Arrange
        var token = Sign(User(Guid.NewGuid()), issuer: "someone-else");

        // Act
        var reading = await Reader().ReadAsync(token, Token);

        // Assert
        Assert.Equal(HeimdallTokenReading.Untrusted, reading);
    }

    [UnitFact]
    public async Task GivenAnotherAudience_WhenRead_ThenItIsNotTrusted()
    {
        // Arrange
        var token = Sign(User(Guid.NewGuid()), audience: $"{TestSettings.HeimdallAudience}-subject-rights");

        // Act
        var reading = await Reader().ReadAsync(token, Token);

        // Assert
        Assert.Equal(HeimdallTokenReading.Untrusted, reading);
    }

    [UnitFact]
    public async Task GivenAnExpiredToken_WhenRead_ThenItIsNotTrusted()
    {
        // Arrange
        var token = Sign(User(Guid.NewGuid()), seconds: 60);
        _clock.Advance(TimeSpan.FromMinutes(2));

        // Act
        var reading = await Reader().ReadAsync(token, Token);

        // Assert
        Assert.Equal(HeimdallTokenReading.Untrusted, reading);
    }

    [UnitFact]
    public async Task GivenATokenSignedByAKeyHeimdallDoesNotPublish_WhenRead_ThenItIsNotTrusted()
    {
        // Arrange
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var token = Sign(User(Guid.NewGuid()), key: JwtKey.FromEcPrivateKeyPem(other.ExportPkcs8PrivateKeyPem()));

        // Act
        var reading = await Reader().ReadAsync(token, Token);

        // Assert
        Assert.Equal(HeimdallTokenReading.Untrusted, reading);
    }

    [UnitTheory]
    [InlineData("")]
    [InlineData("not-a-token")]
    [InlineData("a.b.c")]
    public async Task GivenSomethingThatIsNotAToken_WhenRead_ThenItIsNotTrustedAndNoKeyIsFetched(string token)
    {
        // Act
        var reading = await Reader().ReadAsync(token, Token);

        // Assert
        Assert.Equal(HeimdallTokenReading.Untrusted, reading);
        Assert.Equal(0, _jwksRequests);
    }

    [UnitFact]
    public async Task GivenAnHs256TokenWithAKeyIdOfHeimdall_WhenRead_ThenItIsNotTrusted()
    {
        // Arrange
        var secret = new JwtKey(_key.Id, "an-hs256-secret-that-is-at-least-32-bytes-long");
        var token = new JwtHandler(_clock).CreateToken(new JwtConfiguration(3600, TestSettings.HeimdallIssuer,
            TestSettings.HeimdallAudience, string.Empty, User(Guid.NewGuid()))
        { Keys = [secret], SigningKeyId = secret.Id });

        // Act
        var reading = await Reader().ReadAsync(token, Token);

        // Assert
        Assert.Equal(HeimdallTokenReading.Untrusted, reading);
    }

    [UnitFact]
    public async Task GivenTheKeysOnceFetched_WhenMoreTokensAreRead_ThenTheyAreNotFetchedAgain()
    {
        // Arrange
        var reader = Reader();

        // Act
        await reader.ReadAsync(Sign(User(Guid.NewGuid())), Token);
        await reader.ReadAsync(Sign(User(Guid.NewGuid())), Token);

        // Assert
        Assert.Equal(1, _jwksRequests);
    }

    [UnitFact]
    public async Task GivenAnUnknownKeyIdTwiceWithinAMinute_WhenRead_ThenTheKeysAreFetchedOnlyOnce()
    {
        // Arrange
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var unknown = JwtKey.FromEcPrivateKeyPem(other.ExportPkcs8PrivateKeyPem());
        var reader = Reader();

        // Act
        await reader.ReadAsync(Sign(User(Guid.NewGuid()), key: unknown), Token);
        await reader.ReadAsync(Sign(User(Guid.NewGuid()), key: unknown), Token);
        _clock.Advance(HeimdallJwks.MinimumRefreshInterval);
        await reader.ReadAsync(Sign(User(Guid.NewGuid()), key: unknown), Token);

        // Assert
        Assert.Equal(2, _jwksRequests);
    }

    [UnitFact]
    public async Task GivenHeimdallRotatedItsKey_WhenATokenOfTheNewKeyIsRead_ThenTheKeysAreFetchedAgainAndItIsTrusted()
    {
        // Arrange
        var reader = Reader();
        await reader.ReadAsync(Sign(User(Guid.NewGuid())), Token);
        using var next = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var rotated = JwtKey.FromEcPrivateKeyPem(next.ExportPkcs8PrivateKeyPem());
        _jwksAnswer = () => Json(JwksDocument.From([_key.ToPublicKey(), rotated.ToPublicKey()]));
        _clock.Advance(HeimdallJwks.MinimumRefreshInterval);
        var id = Guid.NewGuid();

        // Act
        var reading = await reader.ReadAsync(Sign(User(id), key: rotated), Token);

        // Assert
        Assert.Equal(HeimdallTokenReading.Trusted(new HeimdallIdentity(id, HeimdallRole.User)), reading);
    }

    public static TheoryData<string, Func<HttpResponseMessage>> BrokenKeySets() => new()
    {
        { "a server error", () => new HttpResponseMessage(HttpStatusCode.InternalServerError) },
        { "a redirect", () => new HttpResponseMessage(HttpStatusCode.Found) },
        { "not a key set", () => Json("<html>a proxy's error page</html>") },
        { "a key set without keys", () => Json("""{"keys":[]}""") },
        { "an oversized key set", () => Json($$"""{"keys":[],"padding":"{{new string('x', HeimdallJwks.MaximumDocumentBytes)}}"}""") },
        { "an unreachable Heimdall", () => throw new HttpRequestException("Connection refused") }
    };

    [UnitTheory]
    [MemberData(nameof(BrokenKeySets))]
    public async Task GivenHeimdallsKeysCannotBeFetched_WhenATokenIsRead_ThenItIsNotTrustedAndTheReasonIsLogged(
        string why, Func<HttpResponseMessage> answer)
    {
        // Arrange
        _jwksAnswer = answer;
        var token = Sign(User(Guid.NewGuid()));

        // Act
        var reading = await Reader().ReadAsync(token, Token);

        // Assert
        Assert.True(reading == HeimdallTokenReading.Untrusted, why);
        var entry = Assert.Single(_logs.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.DoesNotContain(token, entry.ToString());
    }

    [UnitFact]
    public async Task GivenAFetchThatNeverAnswers_WhenATokenIsRead_ThenItGivesUpAfterTheTimeout()
    {
        // Arrange
        var handler = new StubHandler(async (_, cancellation) =>
        {
            await Task.Delay(Timeout.Infinite, cancellation);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var jwks = new HeimdallJwks(new StubHttpClientFactory(handler), _options, TimeProvider.System,
            new LoggerFactory([_logs]).CreateLogger<HeimdallJwks>(), fetchTimeout: TimeSpan.FromMilliseconds(50));
        var reader = new HeimdallTokenReader(jwks, _options, new JwtHandler(_clock));

        // Act
        var reading = await reader.ReadAsync(Sign(User(Guid.NewGuid())), Token);

        // Assert
        Assert.Equal(HeimdallTokenReading.Untrusted, reading);
        Assert.Contains("no answer within", Assert.Single(_logs.Entries).Message);
    }
}
