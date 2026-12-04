using System.IdentityModel.Tokens.Jwt;
using ArturRios.Jwt;
using ArturRios.Mosaic.Shared.Identity;

namespace ArturRios.Mosaic.Infrastructure.Heimdall;

/// <summary>
///     <see cref="IHeimdallTokenReader" /> over the keys <see cref="HeimdallJwks" /> keeps: the signature and the
///     lifetime through <c>ArturRios.Jwt</c>, which checks an EC key's tokens as ES256 only; then the issuer, the
///     audience, that it is a full token naming an identity; then Heimdall's claims for an identity of Mosaic's
///     scope.
/// </summary>
/// <remarks>
///     Heimdall's claims are strings: <c>id</c> the identity's public identifier, <c>role</c> its role's number,
///     <c>scopeId</c> a User's scope, <c>ownedScopeIds</c> the scopes a Scope Admin owns, comma-separated, and
///     <c>mfaPending</c> or <c>subjectRightsOnly</c> on the tokens that are not full ones. A genuine full token whose
///     role and scopes are not Mosaic's is <see cref="HeimdallTokenTrust.OutsideScope" />: an identity of another
///     scope, which the sign-in answers as wrong credentials, never as Heimdall failing.
/// </remarks>
public sealed class HeimdallTokenReader(HeimdallJwks jwks, HeimdallOptions options, JwtHandler handler)
    : IHeimdallTokenReader
{
    private static readonly JwtSecurityTokenHandler s_reader = new();

    public async Task<HeimdallTokenReading> ReadAsync(string token, CancellationToken cancellationToken)
    {
        // Heimdall's tokens name their key; one that does not is not Heimdall's, and costs no fetch.
        if (string.IsNullOrWhiteSpace(token) || handler.GetKeyIdFromToken(token) is not { } keyId)
        {
            return HeimdallTokenReading.Untrusted;
        }

        await jwks.EnsureKnownAsync(keyId, cancellationToken);

        if (!await handler.IsTokenValidAsync(token, jwks.Keys))
        {
            return HeimdallTokenReading.Untrusted;
        }

        var jwt = s_reader.ReadJwtToken(token);

        if (jwt.Issuer != options.TokenIssuer
            || !jwt.Audiences.Contains(options.TokenAudience, StringComparer.Ordinal)
            || Claim(jwt, "mfaPending") is not null
            || Claim(jwt, "subjectRightsOnly") is not null
            || !Guid.TryParse(Claim(jwt, "id"), out var identityId))
        {
            return HeimdallTokenReading.Untrusted;
        }

        return Claim(jwt, "role") switch
        {
            "3" when Guid.TryParse(Claim(jwt, "scopeId"), out var scopeId) && scopeId == options.ScopeId =>
                HeimdallTokenReading.Trusted(new HeimdallIdentity(identityId, HeimdallRole.User)),
            "2" when (Claim(jwt, "ownedScopeIds") ?? string.Empty)
                .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Any(owned => Guid.TryParse(owned, out var ownedId) && ownedId == options.ScopeId) =>
                HeimdallTokenReading.Trusted(new HeimdallIdentity(identityId, HeimdallRole.ScopeAdmin)),
            _ => HeimdallTokenReading.OutsideScope
        };
    }

    private static string? Claim(JwtSecurityToken jwt, string type) =>
        jwt.Claims.FirstOrDefault(claim => claim.Type == type)?.Value;
}
