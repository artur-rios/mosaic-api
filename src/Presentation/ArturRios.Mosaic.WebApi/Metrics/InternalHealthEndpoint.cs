using System.Text.Json;
using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Health;

namespace ArturRios.Mosaic.WebApi.Metrics;

/// <summary>
///     <c>GET /internal/health</c> on the metrics port (Operations &amp; Infrastructure Document §5): every check,
///     Heimdall's and (with payments on) the payment provider's included, with how long each took.
/// </summary>
/// <remarks>
///     <para>The body:</para>
///     <code>
/// {
///   "status": "Healthy | Degraded | Unhealthy",
///   "checks": { "database": "…", "storage": "…", "heimdall": "…", "billing": "…" },
///   "durationsMs": { "database": 3, "storage": 1, "heimdall": 12, "billing": 80 }
/// }
///     </code>
///     <para>
///         200 unless the server is unhealthy, 503 then. A failing Heimdall or payment provider makes it degraded, not
///         unhealthy. The report is kept <see cref="CacheFor" />, so a scraper polling it hard does not turn
///         into load on Heimdall and the provider.
///     </para>
/// </remarks>
public static class InternalHealthEndpoint
{
    public static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(5);

    public static async Task HandleAsync(HttpContext context)
    {
        try
        {
            var report = await context.RequestServices.GetRequiredService<Reports>().GetAsync(context.RequestAborted);

            context.Response.StatusCode = report.Status == HealthStatuses.Unhealthy
                ? StatusCodes.Status503ServiceUnavailable
                : StatusCodes.Status200OK;

            await context.Response.WriteAsJsonAsync(report, JsonSerializerOptions.Web, context.RequestAborted);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The caller left; this branch runs ahead of the exception middleware, and hanging up must not write
            // to the log.
        }
    }

    /// <summary>The report, as served.</summary>
    public sealed record Report(
        string Status,
        IReadOnlyDictionary<string, string> Checks,
        IReadOnlyDictionary<string, long> DurationsMs);

    /// <summary>Runs the report, at most once per <see cref="CacheFor" />, whoever asks.</summary>
    public sealed class Reports(IServiceScopeFactory scopes, TimeProvider clock)
    {
        // The mediator needs only the scope factory, so a singleton can hold its own.
        private readonly QueryMediator _queries = new(scopes);

        private readonly SemaphoreSlim _gate = new(1, 1);
        private Report? _last;
        private DateTimeOffset _at;

        public async Task<Report> GetAsync(CancellationToken cancellationToken)
        {
            await _gate.WaitAsync(cancellationToken);

            try
            {
                if (_last is not null && clock.GetUtcNow() - _at < CacheFor)
                {
                    return _last;
                }

                var result = await _queries.ExecuteQueryAsync<GetHealthReportQuery, HealthReportQueryOutput>(
                    new GetHealthReportQuery { IncludeOptional = true }, CancellationToken.None);

                var output = result.Data!;

                _last = new Report(
                    output.Status,
                    output.Checks.ToDictionary(check => check.Name, check => check.Status),
                    output.Checks.ToDictionary(check => check.Name, check => (long)Math.Round(check.Duration.TotalMilliseconds)));
                _at = clock.GetUtcNow();

                return _last;
            }
            finally
            {
                _gate.Release();
            }
        }
    }
}
