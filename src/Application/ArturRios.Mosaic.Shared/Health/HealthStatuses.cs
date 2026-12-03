namespace ArturRios.Mosaic.Shared.Health;

/// <summary>
///     The health statuses of the health reports (Operations &amp; Infrastructure Document §5.2). Literals rather
///     than an enum, so they serialize as these words without depending on a JSON converter.
/// </summary>
public static class HealthStatuses
{
    public const string Healthy = "Healthy";
    public const string Degraded = "Degraded";
    public const string Unhealthy = "Unhealthy";
}
