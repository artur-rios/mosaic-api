using ArturRios.Mediator.Query;

namespace ArturRios.Mosaic.Query.Output;

/// <summary>The server's health and each check's.</summary>
public class HealthReportQueryOutput : QueryOutput
{
    /// <summary><c>Healthy</c>, <c>Degraded</c> or <c>Unhealthy</c>.</summary>
    public string Status { get; init; } = string.Empty;

    /// <summary>Each check run, in the order the checks are registered.</summary>
    public IReadOnlyList<HealthCheckEntry> Checks { get; init; } = [];
}

/// <summary>One check's result.</summary>
/// <param name="Name">The check's name, such as <c>database</c>.</param>
/// <param name="Status">What it found.</param>
/// <param name="Duration">How long it took.</param>
public sealed record HealthCheckEntry(string Name, string Status, TimeSpan Duration);
