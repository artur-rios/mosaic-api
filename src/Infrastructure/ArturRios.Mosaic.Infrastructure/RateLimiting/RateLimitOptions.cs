using ArturRios.Mosaic.Infrastructure.Configuration;
using ArturRios.Mosaic.Shared.RateLimiting;

namespace ArturRios.Mosaic.Infrastructure.RateLimiting;

/// <summary>A budget of requests per fixed window.</summary>
/// <param name="PermitLimit">How many requests a window allows.</param>
/// <param name="Window">How long a window lasts.</param>
public sealed record RateLimitBudget(int PermitLimit, TimeSpan Window);

/// <summary>
///     The rate limits of the anonymous endpoints (Operations &amp; Infrastructure Document §3, IR-06, NFR-08),
///     from the <c>MOSAIC_RATE_LIMIT_*</c> settings, each optional with the default below.
/// </summary>
/// <remarks>
///     <list type="bullet">
///         <item>
///             <c>MOSAIC_RATE_LIMIT_ADDRESS_PERMIT_LIMIT</c> (20) per <c>MOSAIC_RATE_LIMIT_ADDRESS_WINDOW_SECONDS</c>
///             (60): requests from one address (an IPv4 address, or an IPv6 /56) to the anonymous endpoints.
///         </item>
///         <item>
///             <c>MOSAIC_RATE_LIMIT_TARGET_PERMIT_LIMIT</c> (5) per <c>MOSAIC_RATE_LIMIT_TARGET_WINDOW_SECONDS</c>
///             (300): requests naming one target (an email address, a code), from any address; and an account's
///             closures (UC-08) and vault passphrase changes (UC-12), each counted per account.
///         </item>
///         <item>
///             <c>MOSAIC_RATE_LIMIT_BILLING_EVENTS_PERMIT_LIMIT</c> (120) per
///             <c>MOSAIC_RATE_LIMIT_BILLING_EVENTS_WINDOW_SECONDS</c> (60): the payment provider's events from one
///             address to <c>POST /api/billing/events</c>. Higher than the others because the provider delivers every
///             event of the seller, other apps' included, from a handful of addresses, in bursts after a busy minute.
///         </item>
///         <item>
///             <c>MOSAIC_RATE_LIMIT_RENEWAL_PERMIT_LIMIT</c> (120) per <c>MOSAIC_RATE_LIMIT_RENEWAL_WINDOW_SECONDS</c>
///             (60): session renewals from one address to <c>POST /api/sessions/renew</c> (UC-05), a budget apart from
///             the sign-ins'. Each device renews about once per access-token lifetime (15 minutes by default), so 120
///             a minute lets some 1,800 devices behind one address (an office, a carrier's NAT) renew, and still 120
///             at the shortest lifetime the server allows (60 seconds), while one address cannot flood the endpoint.
///         </item>
///         <item>
///             <c>MOSAIC_RATE_LIMIT_SESSION_PERMIT_LIMIT</c> (10) per <c>MOSAIC_RATE_LIMIT_SESSION_WINDOW_SECONDS</c>
///             (60): renewals of one device session, from any address. A device renews once per access token, and
///             retries a few times when the server could not renew it; ten a minute leaves room for that, not for a
///             stolen or looping token.
///         </item>
///         <item>
///             <c>MOSAIC_RATE_LIMIT_PAIRING_PERMIT_LIMIT</c> (120) per <c>MOSAIC_RATE_LIMIT_PAIRING_WINDOW_SECONDS</c>
///             (60): pairing claims from one address to <c>POST /api/pairings/claim</c> (UC-11), a budget apart from the
///             sign-ins'. A new device asks every few seconds while the User decides, about 20 times a minute, so 120
///             lets a few devices behind one address pair at once.
///         </item>
///         <item>
///             <c>MOSAIC_RATE_LIMIT_CLAIM_PERMIT_LIMIT</c> (60) per <c>MOSAIC_RATE_LIMIT_CLAIM_WINDOW_SECONDS</c>
///             (60): claims of one pairing, from any address: three times what its new device asks.
///         </item>
///         <item>
///             <c>MOSAIC_RATE_LIMIT_CALENDAR_FEED_PERMIT_LIMIT</c> (60) per
///             <c>MOSAIC_RATE_LIMIT_CALENDAR_FEED_WINDOW_SECONDS</c> (3600): an account's fetches through the calendar
///             pass-through (UC-43), from any of its devices. Each web version refreshes its subscriptions at start, every
///             30 minutes and on request, so 60 an hour leaves room for several subscriptions and tabs, not for using the
///             server to hammer a calendar provider or another site.
///         </item>
///         <item>
///             <c>MOSAIC_RATE_LIMIT_CHECKOUT_PERMIT_LIMIT</c> (20) per <c>MOSAIC_RATE_LIMIT_CHECKOUT_WINDOW_SECONDS</c>
///             (3600): an account's checkouts (UC-72), from any of its devices. Each creates a checkout at the payment
///             provider: a User picks a plan a few times, not twenty.
///         </item>
///         <item>
///             <c>MOSAIC_RATE_LIMIT_PLAN_CHANGE_PERMIT_LIMIT</c> (30) per
///             <c>MOSAIC_RATE_LIMIT_PLAN_CHANGE_WINDOW_SECONDS</c> (3600): an account's previews, changes and cancelled
///             changes of its plan (UC-73), from any of its devices, each change of which asks the payment provider: a
///             User confirms a change or two, not thirty.
///         </item>
///         <item>
///             <c>MOSAIC_RATE_LIMIT_PORTAL_PERMIT_LIMIT</c> (20) per <c>MOSAIC_RATE_LIMIT_PORTAL_WINDOW_SECONDS</c> (3600):
///             an account's sessions of the payment provider's customer area (UC-74), from any of its devices, each of
///             which asks the provider: a User opens it a few times, not twenty.
///         </item>
///     </list>
/// </remarks>
public sealed class RateLimitOptions
{
    public const string Prefix = "MOSAIC_RATE_LIMIT_";

    public RateLimitBudget Address { get; init; } = new(20, TimeSpan.FromSeconds(60));

    public RateLimitBudget Target { get; init; } = new(5, TimeSpan.FromSeconds(300));

    public RateLimitBudget BillingEvents { get; init; } = new(120, TimeSpan.FromSeconds(60));

    public RateLimitBudget Renewal { get; init; } = new(120, TimeSpan.FromSeconds(60));

    public RateLimitBudget Session { get; init; } = new(10, TimeSpan.FromSeconds(60));

    public RateLimitBudget Pairing { get; init; } = new(120, TimeSpan.FromSeconds(60));

    public RateLimitBudget Claim { get; init; } = new(60, TimeSpan.FromSeconds(60));

    public RateLimitBudget CalendarFeed { get; init; } = new(60, TimeSpan.FromSeconds(3600));

    public RateLimitBudget Checkout { get; init; } = new(20, TimeSpan.FromSeconds(3600));

    public RateLimitBudget PlanChange { get; init; } = new(30, TimeSpan.FromSeconds(3600));

    public RateLimitBudget Portal { get; init; } = new(20, TimeSpan.FromSeconds(3600));

    /// <summary>The budget <see cref="ITargetRateLimiter" /> spends for <paramref name="scope" />.</summary>
    public RateLimitBudget BudgetOf(string scope) => scope switch
    {
        RateLimitScopes.SessionRenewal => Session,
        RateLimitScopes.PairingClaim => Claim,
        RateLimitScopes.CalendarFeed => CalendarFeed,
        RateLimitScopes.Checkout => Checkout,
        RateLimitScopes.PlanChange => PlanChange,
        RateLimitScopes.Portal => Portal,
        _ => Target
    };

    public static RateLimitOptions Read(SettingsReader settings)
    {
        var defaults = new RateLimitOptions();

        return new RateLimitOptions
        {
            Address = ReadBudget(settings, "ADDRESS", defaults.Address),
            Target = ReadBudget(settings, "TARGET", defaults.Target),
            BillingEvents = ReadBudget(settings, "BILLING_EVENTS", defaults.BillingEvents),
            Renewal = ReadBudget(settings, "RENEWAL", defaults.Renewal),
            Session = ReadBudget(settings, "SESSION", defaults.Session),
            Pairing = ReadBudget(settings, "PAIRING", defaults.Pairing),
            Claim = ReadBudget(settings, "CLAIM", defaults.Claim),
            CalendarFeed = ReadBudget(settings, "CALENDAR_FEED", defaults.CalendarFeed),
            Checkout = ReadBudget(settings, "CHECKOUT", defaults.Checkout),
            PlanChange = ReadBudget(settings, "PLAN_CHANGE", defaults.PlanChange),
            Portal = ReadBudget(settings, "PORTAL", defaults.Portal)
        };
    }

    private static RateLimitBudget ReadBudget(SettingsReader settings, string name, RateLimitBudget fallback) => new(
        (int)settings.Number($"{Prefix}{name}_PERMIT_LIMIT", fallback.PermitLimit, 1, 100_000),
        TimeSpan.FromSeconds(settings.Number($"{Prefix}{name}_WINDOW_SECONDS",
            (long)fallback.Window.TotalSeconds, 1, 86_400)));
}
