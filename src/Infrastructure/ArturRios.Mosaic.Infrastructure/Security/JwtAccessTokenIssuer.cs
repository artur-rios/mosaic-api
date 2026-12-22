using ArturRios.Jwt;
using ArturRios.Mosaic.Shared.Security;

namespace ArturRios.Mosaic.Infrastructure.Security;

/// <summary>
///     Signs device sessions' access tokens through <c>ArturRios.Jwt</c>, with the current key alone, on the
///     server's clock.
/// </summary>
public sealed class JwtAccessTokenIssuer(DeviceSessionOptions options, JwtHandler handler, TimeProvider clock)
    : IAccessTokenIssuer
{
    public AccessToken Issue(DeviceSessionIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);

        var expiresAt = clock.GetUtcNow() + options.AccessTokenLifetime;

        var token = handler.CreateToken(new JwtConfiguration(
            options.AccessTokenLifetime.TotalSeconds,
            options.Issuer,
            options.Audience,
            options.SigningKey,
            new Dictionary<string, string>
            {
                [DeviceSessionClaims.Device] = identity.DeviceId.ToString(),
                [DeviceSessionClaims.Account] = identity.AccountId.ToString(),
                [DeviceSessionClaims.DeviceKind] = identity.Kind.ToString(),
                [DeviceSessionClaims.TokenUse] = DeviceSessionClaims.AccessUse
            }));

        return new AccessToken(token, expiresAt);
    }
}
