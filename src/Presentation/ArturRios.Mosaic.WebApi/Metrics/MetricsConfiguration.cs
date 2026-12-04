using ArturRios.Mosaic.Shared.Metrics;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;

namespace ArturRios.Mosaic.WebApi.Metrics;

/// <summary>
///     The metrics pipeline (Operations &amp; Infrastructure Document §4, IR-08): OpenTelemetry's ASP.NET Core and
///     HTTP client instrumentation, the runtime's, Kestrel's, EF Core's and Npgsql's own meters, and
///     <see cref="MosaicMetrics" />, exported for Prometheus on the metrics port.
/// </summary>
public static class MetricsConfiguration
{
    public const string ServiceName = "mosaic-api";

    private static readonly string[] s_meters =
    [
        "System.Runtime",
        "Microsoft.AspNetCore.Server.Kestrel",
        "Microsoft.AspNetCore.Http.Connections",
        "Microsoft.EntityFrameworkCore",
        "Npgsql",
        MosaicMetrics.MeterName
    ];

    public static IServiceCollection AddMosaicMetrics(this IServiceCollection services, MetricsOptions options)
    {
        if (!options.Enabled)
        {
            return services;
        }

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(ServiceName))
            .WithMetrics(metrics => metrics
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddMeter(s_meters)
                .AddPrometheusExporter());

        return services;
    }

    /// <summary>
    ///     Answers every request on the metrics port, and nothing else: the scrape, the internal health report,
    ///     or a 404. Requests on the public port fall through, <c>/metrics</c> and <c>/internal/health</c>
    ///     included, and find no such endpoint there.
    /// </summary>
    public static IApplicationBuilder UseMosaicMetrics(this IApplicationBuilder app, MetricsOptions options)
    {
        if (!options.Enabled)
        {
            return app;
        }

        app.UseOpenTelemetryPrometheusScrapingEndpoint(options.IsScrapeRequest);

        app.MapWhen(options.IsInternalHealthRequest, health => health.Run(InternalHealthEndpoint.HandleAsync));

        app.MapWhen(options.IsMetricsPort, closed => closed.Run(context =>
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;

            return Task.CompletedTask;
        }));

        return app;
    }
}
