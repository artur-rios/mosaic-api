namespace ArturRios.Mosaic.WebApi.Metrics;

/// <summary>
///     Where the private endpoints are served: the port <c>MOSAIC_METRICS_PORT</c> names (9464 by default,
///     <c>0</c> to switch them off), never published outside the host.
/// </summary>
/// <remarks>
///     The port is recognised by the connection's local port, never by the <c>Host</c> header: the reverse proxy
///     forwards the caller's own <c>Host</c>, so it is the caller's to choose, and the local port is not.
/// </remarks>
public sealed class MetricsOptions
{
    public const string ScrapePath = "/metrics";
    public const string InternalHealthPath = "/internal/health";

    public static MetricsOptions Disabled { get; } = new(0);

    public MetricsOptions(int port) => Port = port;

    public int Port { get; }

    public bool Enabled => Port > 0;

    public bool IsMetricsPort(HttpContext context) => Enabled && context.Connection.LocalPort == Port;

    public bool IsScrapeRequest(HttpContext context) =>
        IsMetricsPort(context) && context.Request.Path.Equals(ScrapePath, StringComparison.OrdinalIgnoreCase);

    public bool IsInternalHealthRequest(HttpContext context) =>
        IsMetricsPort(context)
        && HttpMethods.IsGet(context.Request.Method)
        && context.Request.Path.Equals(InternalHealthPath, StringComparison.OrdinalIgnoreCase);
}
