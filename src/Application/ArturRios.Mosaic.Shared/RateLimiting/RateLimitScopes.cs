namespace ArturRios.Mosaic.Shared.RateLimiting;

/// <summary>
///     The <see cref="ITargetRateLimiter" /> scopes that have a budget of their own; every other scope spends the
///     per-target budget.
/// </summary>
public static class RateLimitScopes
{
    /// <summary>
    ///     A device session's renewals (UC-05, NFR-08), counted per session once its renewal token has named it, from
    ///     any address: the <c>MOSAIC_RATE_LIMIT_SESSION_*</c> budget, so a stolen or looping token cannot hammer the
    ///     endpoint.
    /// </summary>
    public const string SessionRenewal = "session-renewal";
}
