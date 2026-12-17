using System.Diagnostics.Metrics;

namespace ArturRios.Mosaic.Shared.Metrics;

/// <summary>
///     Mosaic's own meter (Operations &amp; Infrastructure Document §4), exported with the platform's on the
///     metrics port. The use cases add their instruments here as they arrive: uploads, conflicts, quota
///     refusals, refusals to agent devices, purged items, subscriptions by plan and status.
/// </summary>
/// <remarks>
///     Tags carry fixed words only, never an identifier or a value from a request: a tag's values are kept by
///     Prometheus for ever, and an account or device identifier there would be both personal data and an
///     unbounded series.
/// </remarks>
public static class MosaicMetrics
{
    public const string MeterName = "ArturRios.Mosaic";

    private static readonly Meter s_meter = new(MeterName);

    private static readonly UpDownCounter<long> s_hubConnections = s_meter.CreateUpDownCounter<long>(
        "mosaic.hub.connections",
        description: "Devices connected to the sync hub.");

    private static readonly Counter<long> s_billingEvents = s_meter.CreateCounter<long>(
        "mosaic.billing.events",
        description: "The payment provider's events received, by outcome: applied, recorded (nothing to change), repeated, "
                     + "ignored (not a subscription's), unknown-subscription (of no account here), account-mismatch, "
                     + "refused or unavailable; and duplicate-subscription, a second paid subscription of an account whose "
                     + "own is live.");

    private static readonly Counter<long> s_jobRuns = s_meter.CreateCounter<long>(
        "mosaic.jobs.runs",
        description: "Runs of the daily jobs, by job and outcome: succeeded or failed.");

    private static readonly Counter<long> s_agentDeviceRefusals = s_meter.CreateCounter<long>(
        "mosaic.agent_devices.refusals",
        description: "Requests refused to agent devices, by operation (System Requirements Document §7).");

    private static readonly Counter<long> s_uploads = s_meter.CreateCounter<long>(
        "mosaic.sync.uploads",
        description: "Item uploads, by outcome: stored, conflict, item-too-large, quota-exceeded, subscription-required, "
                     + "payment-overdue, deleted or unavailable.");

    private static readonly Counter<long> s_deletions = s_meter.CreateCounter<long>(
        "mosaic.sync.deletions",
        description: "Permanent deletions of items, by who asked (device or purge) and outcome: deleted, not-found, "
                     + "not-in-trash or unavailable.");

    private static readonly Counter<long> s_calendarFeeds = s_meter.CreateCounter<long>(
        "mosaic.calendar.feeds",
        description: "Fetches through the calendar pass-through, by outcome: fetched, address-invalid, address-not-public, "
                     + "unreachable, error-status, too-many-redirects, too-large, too-slow or rate-limited.");

    private static readonly Counter<long> s_checkouts = s_meter.CreateCounter<long>(
        "mosaic.billing.checkouts",
        description: "Checkouts started (UC-72), by outcome: started, payments-disabled, plan-invalid, subscription-live, "
                     + "subscription-unpaid, rate-limited or unavailable.");

    private static readonly Counter<long> s_planChanges = s_meter.CreateCounter<long>(
        "mosaic.billing.plan_changes",
        description: "Changes of plan (UC-73), by operation (preview, change or keep) and outcome, such as now, scheduled, "
                     + "kept, or the refusal's code.");

    private static readonly Counter<long> s_portalSessions = s_meter.CreateCounter<long>(
        "mosaic.billing.portal_sessions",
        description: "Sessions of the payment provider's customer area (UC-74), by outcome: opened, payments-disabled, "
                     + "no-paid-subscription, rate-limited or unavailable.");

    private static readonly Counter<long> s_grants = s_meter.CreateCounter<long>(
        "mosaic.billing.grants",
        description: "The Owner's grants and their removals (UC-77), by operation (grant or removal) and outcome: granted, "
                     + "removed, or the refusal's code, such as not-owner, account-not-found or paid-subscription-live.");

    public static void HubConnected() => s_hubConnections.Add(1);

    public static void HubDisconnected() => s_hubConnections.Add(-1);

    /// <param name="outcome">
    ///     <c>applied</c>, <c>recorded</c>, <c>repeated</c>, <c>ignored</c>, <c>unknown-subscription</c>,
    ///     <c>account-mismatch</c>, <c>refused</c>, <c>unavailable</c>, or <c>duplicate-subscription</c> beside one of them.
    /// </param>
    public static void BillingEvent(string outcome) =>
        s_billingEvents.Add(1, new KeyValuePair<string, object?>("outcome", outcome));

    /// <param name="job">The job's name.</param>
    /// <param name="succeeded">Whether the run ended without an exception.</param>
    public static void JobRun(string job, bool succeeded) =>
        s_jobRuns.Add(1, new KeyValuePair<string, object?>("job", job),
            new KeyValuePair<string, object?>("outcome", succeeded ? "succeeded" : "failed"));

    /// <param name="operation">What the agent device asked for, as a fixed word such as <c>account</c>.</param>
    public static void AgentDeviceRefused(string operation) =>
        s_agentDeviceRefusals.Add(1, new KeyValuePair<string, object?>("operation", operation));

    /// <param name="outcome">
    ///     <c>stored</c>, <c>conflict</c>, <c>item-too-large</c>, <c>quota-exceeded</c>, <c>subscription-required</c>,
    ///     <c>payment-overdue</c>, <c>deleted</c> or <c>unavailable</c>.
    /// </param>
    public static void Upload(string outcome) =>
        s_uploads.Add(1, new KeyValuePair<string, object?>("outcome", outcome));

    /// <param name="by"><c>device</c> (UC-52) or <c>purge</c> (UC-53).</param>
    /// <param name="outcome"><c>deleted</c>, <c>not-found</c>, <c>not-in-trash</c> or <c>unavailable</c>.</param>
    public static void ItemDeletion(string by, string outcome) =>
        s_deletions.Add(1, new KeyValuePair<string, object?>("by", by),
            new KeyValuePair<string, object?>("outcome", outcome));

    /// <param name="outcome">
    ///     <c>fetched</c>, one of the pass-through's reasons (<c>address-invalid</c>, <c>address-not-public</c>,
    ///     <c>unreachable</c>, <c>error-status</c>, <c>too-many-redirects</c>, <c>too-large</c>, <c>too-slow</c>) or
    ///     <c>rate-limited</c>. Never the address.
    /// </param>
    public static void CalendarFeed(string outcome) =>
        s_calendarFeeds.Add(1, new KeyValuePair<string, object?>("outcome", outcome));

    /// <param name="outcome">
    ///     <c>started</c>, <c>payments-disabled</c>, <c>plan-invalid</c>, <c>subscription-live</c>,
    ///     <c>subscription-unpaid</c>, <c>rate-limited</c> or <c>unavailable</c>. Never the account.
    /// </param>
    public static void Checkout(string outcome) =>
        s_checkouts.Add(1, new KeyValuePair<string, object?>("outcome", outcome));

    /// <param name="operation">
    ///     <c>preview</c>, <c>change</c> or <c>keep</c> (the endpoints).
    /// </param>
    /// <param name="outcome">A fixed word, such as <c>now</c>, <c>scheduled</c>, <c>kept</c> or a refusal's code. Never the account.</param>
    public static void PlanChange(string operation, string outcome) =>
        s_planChanges.Add(1, new KeyValuePair<string, object?>("operation", operation),
            new KeyValuePair<string, object?>("outcome", outcome));

    /// <param name="outcome">
    ///     <c>opened</c>, <c>payments-disabled</c>, <c>no-paid-subscription</c>, <c>rate-limited</c> or
    ///     <c>unavailable</c>. Never the account, nor a link.
    /// </param>
    public static void PortalSession(string outcome) =>
        s_portalSessions.Add(1, new KeyValuePair<string, object?>("outcome", outcome));

    /// <param name="operation"><c>grant</c> or <c>removal</c>.</param>
    /// <param name="outcome">
    ///     <c>granted</c>, <c>removed</c>, or the refusal's code, such as <c>not-owner</c>. Never the account, the email
    ///     or the identity.
    /// </param>
    public static void OwnerCommand(string operation, string outcome) =>
        s_grants.Add(1, new KeyValuePair<string, object?>("operation", operation),
            new KeyValuePair<string, object?>("outcome", outcome));
}
