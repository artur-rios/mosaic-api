using ArturRios.Mosaic.Infrastructure.Security;
using ArturRios.Util.WebApi.Security.Interfaces;
using ArturRios.Util.WebApi.Security.Records;

namespace ArturRios.Mosaic.WebApi.Security;

/// <summary>
///     The one token Util.WebApi's <c>AuthenticationMiddleware</c> accepts: a device session's access token
///     (IR-04), checked by <see cref="AccessTokenReader" />. The refusal says nothing about why, so a caller
///     cannot tell an expired token from a forged one.
/// </summary>
public sealed class DeviceSessionTokenValidator(AccessTokenReader reader) : ITokenValidator
{
    public const string Refusal = "The access token is invalid or expired.";

    public async Task<TokenValidationResult> ValidateAsync(string token, HttpContext context)
    {
        var identity = await reader.ReadAsync(token);

        return identity is null
            ? new TokenValidationResult(null, Refusal)
            : new TokenValidationResult(new DeviceSessionUser(identity), null);
    }
}
