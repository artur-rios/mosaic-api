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

    private static readonly Counter<long> s_paddleNotifications = s_meter.CreateCounter<long>(
        "mosaic.paddle.notifications",
        description: "Paddle notifications received, by outcome: recorded, repeated or refused.");

    private static readonly Counter<long> s_jobRuns = s_meter.CreateCounter<long>(
        "mosaic.jobs.runs",
        description: "Runs of the daily jobs, by job and outcome: succeeded or failed.");

    private static readonly Counter<long> s_agentDeviceRefusals = s_meter.CreateCounter<long>(
        "mosaic.agent_devices.refusals",
        description: "Requests refused to agent devices, by operation (System Requirements Document §7).");

    private static readonly Counter<long> s_uploads = s_meter.CreateCounter<long>(
        "mosaic.sync.uploads",
        description: "Item uploads, by outcome: stored, conflict, item-too-large, quota-exceeded, subscription-required, "
                     + "deleted or unavailable.");

    private static readonly Counter<long> s_deletions = s_meter.CreateCounter<long>(
        "mosaic.sync.deletions",
        description: "Permanent deletions of items, by who asked (device or purge) and outcome: deleted, not-found, "
                     + "not-in-trash or unavailable.");

    public static void HubConnected() => s_hubConnections.Add(1);

    public static void HubDisconnected() => s_hubConnections.Add(-1);

    /// <param name="outcome"><c>recorded</c>, <c>repeated</c> or <c>refused</c>.</param>
    public static void PaddleNotification(string outcome) =>
        s_paddleNotifications.Add(1, new KeyValuePair<string, object?>("outcome", outcome));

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
    ///     <c>deleted</c> or <c>unavailable</c>.
    /// </param>
    public static void Upload(string outcome) =>
        s_uploads.Add(1, new KeyValuePair<string, object?>("outcome", outcome));

    /// <param name="by"><c>device</c> (UC-52) or <c>purge</c> (UC-53).</param>
    /// <param name="outcome"><c>deleted</c>, <c>not-found</c>, <c>not-in-trash</c> or <c>unavailable</c>.</param>
    public static void ItemDeletion(string by, string outcome) =>
        s_deletions.Add(1, new KeyValuePair<string, object?>("by", by),
            new KeyValuePair<string, object?>("outcome", outcome));
}
