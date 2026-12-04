using ArturRios.Jwt;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Infrastructure.Security;
using ArturRios.Mosaic.Infrastructure.Tests.Support;
using ArturRios.Mosaic.Shared.Security;
using ArturRios.Util.Test.Attributes;
using Microsoft.Extensions.Time.Testing;

namespace ArturRios.Mosaic.Infrastructure.Tests.Security;

public class AccessTokenTests
{
    private static readonly DeviceSessionIdentity s_identity = new(
        Guid.Parse("0f0e0d0c-0b0a-4908-8706-050403020100"),
        Guid.Parse("10203040-5060-4708-890a-0b0c0d0e0f10"),
        DeviceKind.Agent);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero));

    private static DeviceSessionOptions Options(string key = TestSettings.SigningKey, string? previous = null) => new()
    {
        SigningKey = key,
        PreviousSigningKey = previous,
        Issuer = "mosaic-unit-tests",
        Audience = "mosaic-unit-tests-devices",
        AccessTokenLifetime = TimeSpan.FromMinutes(15)
    };

    private AccessToken Issue(DeviceSessionOptions options) =>
        new JwtAccessTokenIssuer(options, new JwtHandler(_clock), _clock).Issue(s_identity);

    private Task<DeviceSessionIdentity?> Read(DeviceSessionOptions options, string? token) =>
        new AccessTokenReader(options, new JwtHandler(_clock)).ReadAsync(token);

    [UnitFact]
    public async Task GivenAnIssuedToken_WhenRead_ThenItNamesTheAccountTheDeviceAndItsKind()
    {
        // Arrange
        var options = Options();
        var token = Issue(options);

        // Act
        var identity = await Read(options, token.Token);

        // Assert
        Assert.Equal(s_identity, identity);
        Assert.Equal(_clock.GetUtcNow() + TimeSpan.FromMinutes(15), token.ExpiresAt);
    }

    [UnitFact]
    public async Task GivenAnExpiredToken_WhenRead_ThenItIsRefused()
    {
        // Arrange
        var options = Options();
        var token = Issue(options);

        // Act
        _clock.Advance(TimeSpan.FromMinutes(16));
        var identity = await Read(options, token.Token);

        // Assert
        Assert.Null(identity);
    }

    [UnitFact]
    public async Task GivenATokenSignedWithTheKeyBeforeARotation_WhenReadDuringIt_ThenItIsAccepted()
    {
        // Arrange
        var token = Issue(Options(TestSettings.PreviousSigningKey));
        var rotated = Options(TestSettings.SigningKey, TestSettings.PreviousSigningKey);

        // Act
        var identity = await Read(rotated, token.Token);

        // Assert
        Assert.Equal(s_identity, identity);
    }

    [UnitFact]
    public async Task GivenATokenSignedWithAKeyTheServerDoesNotHold_WhenRead_ThenItIsRefused()
    {
        // Arrange
        var token = Issue(Options("unit-tests-a-key-the-server-never-had-000"));

        // Act
        var identity = await Read(Options(), token.Token);

        // Assert
        Assert.Null(identity);
    }

    [UnitTheory]
    [InlineData("another-issuer", "mosaic-unit-tests-devices")]
    [InlineData("mosaic-unit-tests", "another-audience")]
    public async Task GivenATokenForAnotherIssuerOrAudience_WhenRead_ThenItIsRefused(string issuer, string audience)
    {
        // Arrange
        var token = new JwtHandler(_clock).CreateToken(new JwtConfiguration(900, issuer, audience, TestSettings.SigningKey,
            new Dictionary<string, string>
            {
                [DeviceSessionClaims.Device] = s_identity.DeviceId.ToString(),
                [DeviceSessionClaims.Account] = s_identity.AccountId.ToString(),
                [DeviceSessionClaims.DeviceKind] = "Full",
                [DeviceSessionClaims.TokenUse] = DeviceSessionClaims.AccessUse
            }));

        // Act
        var identity = await Read(Options(), token);

        // Assert
        Assert.Null(identity);
    }

    [UnitTheory]
    [InlineData(DeviceSessionClaims.TokenUse, "renewal")]
    [InlineData(DeviceSessionClaims.Device, "not-a-uuid")]
    [InlineData(DeviceSessionClaims.Account, "not-a-uuid")]
    [InlineData(DeviceSessionClaims.DeviceKind, "Browser")]
    [InlineData(DeviceSessionClaims.DeviceKind, "7")]
    public async Task GivenATokenWithAClaimTheServerDoesNotIssue_WhenRead_ThenItIsRefused(string claim, string value)
    {
        // Arrange
        var claims = new Dictionary<string, string>
        {
            [DeviceSessionClaims.Device] = s_identity.DeviceId.ToString(),
            [DeviceSessionClaims.Account] = s_identity.AccountId.ToString(),
            [DeviceSessionClaims.DeviceKind] = "Full",
            [DeviceSessionClaims.TokenUse] = DeviceSessionClaims.AccessUse,
            [claim] = value
        };
        var token = new JwtHandler(_clock).CreateToken(new JwtConfiguration(900, "mosaic-unit-tests",
            "mosaic-unit-tests-devices", TestSettings.SigningKey, claims));

        // Act
        var identity = await Read(Options(), token);

        // Assert
        Assert.Null(identity);
    }

    [UnitTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not.a.token")]
    public async Task GivenSomethingThatIsNotAToken_WhenRead_ThenItIsRefused(string? token)
    {
        // Arrange
        var options = Options();

        // Act
        var identity = await Read(options, token);

        // Assert
        Assert.Null(identity);
    }

    [UnitTheory]
    [InlineData(null, 1)]
    [InlineData(TestSettings.SigningKey, 1)]
    [InlineData(TestSettings.PreviousSigningKey, 2)]
    public void GivenAPreviousKeyOrNone_WhenTheValidationKeysAreListed_ThenThePreviousOneIsAddedOnlyWhenDistinct(
        string? previous, int expected)
    {
        // Arrange
        var options = Options(TestSettings.SigningKey, previous);

        // Act
        var keys = options.ValidationKeys;

        // Assert
        Assert.Equal(expected, keys.Count);
        Assert.Equal(TestSettings.SigningKey, keys[0].Secret);
    }
}
