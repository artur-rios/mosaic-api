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

    /// <summary>
    ///     A pairing's claims (UC-11 step 6, NFR-08), counted per pairing once its claim token has named it, from any
    ///     address: the <c>MOSAIC_RATE_LIMIT_CLAIM_*</c> budget. The new device asks every few seconds until the User
    ///     decides, and no more.
    /// </summary>
    public const string PairingClaim = "pairing-claim";

    /// <summary>
    ///     An account's fetches through the calendar pass-through (UC-43, FR-CA-11), from any of its devices: the
    ///     <c>MOSAIC_RATE_LIMIT_CALENDAR_FEED_*</c> budget, 60 an hour by default, so a device cannot use the server to
    ///     hammer a calendar provider or another site.
    /// </summary>
    public const string CalendarFeed = "calendar-feed";

    /// <summary>
    ///     An account's checkouts (UC-72 step 2), from any of its devices: the <c>MOSAIC_RATE_LIMIT_CHECKOUT_*</c> budget, 20
    ///     an hour by default, so a device cannot use the server to create checkouts at the payment provider without end.
    /// </summary>
    public const string Checkout = "checkout";

    /// <summary>
    ///     An account's previews, changes and cancelled changes of its plan (UC-73), from any of its devices: the
    ///     <c>MOSAIC_RATE_LIMIT_PLAN_CHANGE_*</c> budget, 30 an hour by default, since a change asks the payment
    ///     provider.
    /// </summary>
    public const string PlanChange = "plan-change";

    /// <summary>
    ///     An account's sessions of the payment provider's customer area (UC-74 step 1), from any of its devices: the
    ///     <c>MOSAIC_RATE_LIMIT_PORTAL_*</c> budget, 20 an hour by default, since each asks the provider for one.
    /// </summary>
    public const string Portal = "portal";
}
