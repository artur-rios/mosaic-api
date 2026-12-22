using System.IdentityModel.Tokens.Jwt;
using ArturRios.Jwt;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Security;

namespace ArturRios.Mosaic.Infrastructure.Security;

/// <summary>
///     Checks a device session's access token and says whose it is (FR-AC-12): signed with the current or the
///     previous key, unexpired on the server's clock, for the configured issuer and audience, an access token,
///     naming a device, an account and a device kind. Anything else is refused.
/// </summary>
/// <remarks>
///     The signature and lifetime come first, through <c>ArturRios.Jwt</c>, which pins HS256 whatever the
///     token's header says; the claims are only read from a token that passed. Ending a session before its
///     token expires (sign-out, device removal) is checked by the session use cases against the stored session.
/// </remarks>
public sealed class AccessTokenReader(DeviceSessionOptions options, JwtHandler handler)
{
    private static readonly JwtSecurityTokenHandler s_reader = new();

    /// <summary>Whose token it is, or <see langword="null" /> when it is not a valid access token.</summary>
    public async Task<DeviceSessionIdentity?> ReadAsync(string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || !await handler.IsTokenValidAsync(token, options.ValidationKeys))
        {
            return null;
        }

        var jwt = s_reader.ReadJwtToken(token);

        if (jwt.Issuer != options.Issuer
            || !jwt.Audiences.Contains(options.Audience, StringComparer.Ordinal)
            || Claim(jwt, DeviceSessionClaims.TokenUse) != DeviceSessionClaims.AccessUse
            || !Guid.TryParse(Claim(jwt, DeviceSessionClaims.Device), out var deviceId)
            || !Guid.TryParse(Claim(jwt, DeviceSessionClaims.Account), out var accountId)
            || !Enum.TryParse<DeviceKind>(Claim(jwt, DeviceSessionClaims.DeviceKind), ignoreCase: false, out var kind)
            || !Enum.IsDefined(kind))
        {
            return null;
        }

        return new DeviceSessionIdentity(accountId, deviceId, kind);
    }

    private static string? Claim(JwtSecurityToken jwt, string type) =>
        jwt.Claims.FirstOrDefault(claim => claim.Type == type)?.Value;
}
