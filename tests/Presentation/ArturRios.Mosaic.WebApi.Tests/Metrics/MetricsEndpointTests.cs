using System.Net;
using System.Text.Json;
using ArturRios.Billing.Moneta.Registration;
using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Functional;
using Microsoft.Extensions.DependencyInjection;

namespace ArturRios.Mosaic.WebApi.Tests.Metrics;

public class MetricsEndpointTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private const int MetricsPort = 9464;

    /// <summary>A server with metrics on, every request arriving on the metrics port, or on the public one.</summary>
    private WebApiHost<Program> StartWithMetrics(bool onMetricsPort, Action<WebApiHostOptions>? configure = null)
    {
        Env.Set("MOSAIC_METRICS_PORT", MetricsPort.ToString());

        return StartServer(options =>
        {
            configure?.Invoke(options);
            options.LocalPort = onMetricsPort ? MetricsPort : 8080;
        });
    }

    private static async Task<JsonElement> InternalHealthAsync(WebApiHost<Program> server, HttpStatusCode expected)
    {
        var response = await server.Client.GetAsync("/internal/health", Token);

        Assert.Equal(expected, response.StatusCode);

        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token)).RootElement;
    }

    [FunctionalFact]
    public async Task GivenMetricsOn_WhenPrometheusScrapesTheMetricsPort_ThenTheMetricsAreServedWithoutAToken()
    {
        // Arrange
        var server = StartWithMetrics(onMetricsPort: true);
        await server.Client.GetAsync("/healthcheck", Token);

        // Act
        var response = await server.Client.GetAsync("/metrics", Token);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("target_info", await response.Content.ReadAsStringAsync(Token));
    }

    [FunctionalFact]
    public async Task GivenHeimdallReady_WhenTheInternalHealthIsAsked_ThenEveryCheckIsHealthyWithItsDuration()
    {
        // Arrange
        var server = StartWithMetrics(onMetricsPort: true);

        // Act
        var report = await InternalHealthAsync(server, HttpStatusCode.OK);

        // Assert
        Assert.Equal("Healthy", report.GetProperty("status").GetString());
        var checks = report.GetProperty("checks");
        Assert.Equal(["database", "storage", "heimdall"], checks.EnumerateObject().Select(check => check.Name));
        Assert.All(checks.EnumerateObject(), check => Assert.Equal("Healthy", check.Value.GetString()));
        Assert.Equal(["database", "storage", "heimdall"],
            report.GetProperty("durationsMs").EnumerateObject().Select(duration => duration.Name));
        Assert.All(report.GetProperty("durationsMs").EnumerateObject(), duration => Assert.True(duration.Value.GetInt64() >= 0));
    }

    [FunctionalFact]
    public async Task GivenHeimdallDown_WhenTheInternalHealthIsAsked_ThenTheServerIsDegradedNotUnhealthy()
    {
        // Arrange
        Fixture.Heimdall.ReadinessStatus = 503;

        try
        {
            var server = StartWithMetrics(onMetricsPort: true);

            // Act
            var report = await InternalHealthAsync(server, HttpStatusCode.OK);

            // Assert
            Assert.Equal("Degraded", report.GetProperty("status").GetString());
            Assert.Equal("Degraded", report.GetProperty("checks").GetProperty("heimdall").GetString());
        }
        finally
        {
            Fixture.Heimdall.ReadinessStatus = 200;
        }
    }

    [FunctionalFact]
    public async Task GivenTheStorageGone_WhenTheInternalHealthIsAsked_ThenTheServerIsUnhealthy()
    {
        // Arrange
        var storage = Path.Combine(Fixture.StorageRoot, "..", $"gone-{Guid.NewGuid():N}");
        Env.Set("MOSAIC_STORAGE_PATH", storage);
        var server = StartWithMetrics(onMetricsPort: true);
        Directory.Delete(storage);

        // Act
        var report = await InternalHealthAsync(server, HttpStatusCode.ServiceUnavailable);

        // Assert
        Assert.Equal("Unhealthy", report.GetProperty("status").GetString());
    }

    [FunctionalTheory]
    [InlineData(false, "Healthy", "Healthy")]
    [InlineData(true, "Unhealthy", "Degraded")]
    public async Task GivenPaymentsOn_WhenTheInternalHealthIsAsked_ThenMonetasReachabilityIsIncluded(
        bool monetaDown, string billing, string server)
    {
        // Arrange
        foreach (var (name, value) in FunctionalFixture.PaymentsOn())
        {
            Env.Set(name, value);
        }

        var moneta = new FakeMoneta();

        if (monetaDown)
        {
            moneta.Unavailable(FakeMoneta.Products);
        }

        var host = StartWithMetrics(onMetricsPort: true, options => options.ConfigureServices = services =>
            services.AddHttpClient(MonetaBillingRegistration.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => moneta));

        // Act
        var report = await InternalHealthAsync(host, HttpStatusCode.OK);

        // Assert
        Assert.Equal(billing, report.GetProperty("checks").GetProperty("billing").GetString());
        Assert.Equal(server, report.GetProperty("status").GetString());
        Assert.Equal($"Bearer {FunctionalFixture.MonetaApiKey}", moneta.LastAuthorization);
    }

    [FunctionalFact]
    public async Task GivenTheReportWasJustMade_WhenAskedAgainAtOnce_ThenItIsServedFromTheCache()
    {
        // Arrange
        foreach (var (name, value) in FunctionalFixture.PaymentsOn())
        {
            Env.Set(name, value);
        }

        var moneta = new FakeMoneta();
        var server = StartWithMetrics(onMetricsPort: true, options => options.ConfigureServices = services =>
            services.AddHttpClient(MonetaBillingRegistration.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => moneta));
        await InternalHealthAsync(server, HttpStatusCode.OK);

        // Act
        await InternalHealthAsync(server, HttpStatusCode.OK);

        // Assert
        Assert.Single(moneta.Calls);
    }

    [FunctionalTheory]
    [InlineData("/api/about")]
    [InlineData("/healthcheck")]
    [InlineData("/anything")]
    public async Task GivenTheMetricsPort_WhenAnythingElseIsAsked_ThenItIsNotFound(string path)
    {
        // Arrange
        var server = StartWithMetrics(onMetricsPort: true);

        // Act
        var response = await server.Client.GetAsync(path, Token);

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [FunctionalTheory]
    [InlineData("/metrics")]
    [InlineData("/internal/health")]
    public async Task GivenThePublicPort_WhenThePrivateEndpointsAreAsked_ThenTheyAreNotServed(string path)
    {
        // Arrange
        var server = StartWithMetrics(onMetricsPort: false);

        // Act
        var response = await server.Client.GetAsync(path, Token);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
