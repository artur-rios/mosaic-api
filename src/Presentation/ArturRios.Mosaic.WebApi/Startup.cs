using ArturRios.Data.PostgreSql;
using ArturRios.Data.Relational.Core.DependencyInjection;
using ArturRios.Mosaic.Command.Registration;
using ArturRios.Mosaic.Data.Configuration;
using ArturRios.Mosaic.Infrastructure.Billing;
using ArturRios.Mosaic.Infrastructure.CalendarFeeds;
using ArturRios.Mosaic.Infrastructure.Configuration;
using ArturRios.Mosaic.Infrastructure.Registration;
using ArturRios.Mosaic.Query.Registration;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Mosaic.WebApi.Configuration;
using ArturRios.Mosaic.WebApi.Controllers;
using ArturRios.Mosaic.WebApi.Hubs;
using ArturRios.Mosaic.WebApi.Metrics;
using ArturRios.Mosaic.WebApi.RateLimiting;
using ArturRios.Mosaic.WebApi.Security;
using ArturRios.Util.WebApi.Configuration;
using ArturRios.Util.WebApi.Security.Interfaces;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Net.Http.Headers;
using Serilog;
using Serilog.Extensions.Logging;
using TokenAuthenticationOptions = ArturRios.Util.WebApi.Security.Configuration.AuthenticationOptions;

namespace ArturRios.Mosaic.WebApi;

/// <summary>
///     Builds the server on Util.WebApi's standard sequence: configuration, controllers, the invalid-model-state
///     envelope and Swagger (in Development and Local only), then <see cref="ConfigureServices" />, then the
///     standard pipeline (forwarded headers, tracing, exceptions, Swagger, CORS, authentication) and the
///     controllers.
/// </summary>
/// <remarks>
///     What the standard pipeline has no place for goes around it: the metrics port and the hub's access token
///     ahead of it, through <see cref="EdgePipeline" />; rate limiting and the sync hub after it, in
///     <see cref="CreateApplication" />. Call <see cref="CreateApplication" />, not <c>Build</c>.
/// </remarks>
public class Startup : WebApiStartup
{
    public const string CorsPolicyName = "MosaicWeb";

    private ServerSettings? _settings;

    public Startup(string[] args) : base(args)
    {
        // Serilog alone writes the log. The host's default providers (a plain-text console among them) are
        // removed rather than doubled; a provider registered on purpose, such as a test's recorder, still
        // receives every event Serilog lets through, after its level overrides.
        var providers = new LoggerProviderCollection();

        // First, so every later step has somewhere to log.
        LoggingConfiguration.Configure(providers);

        Builder.Logging.ClearProviders();
        Builder.Host.UseSerilog(providers: providers);

        Log.Information("Building the server in the {Environment} environment", Builder.Environment.EnvironmentName);
    }

    /// <summary>The settings the server was built with, once <see cref="CreateApplication" /> has run.</summary>
    public ServerSettings Settings => _settings ?? throw new InvalidOperationException("The server is not built yet.");

    /// <summary>Builds the server and completes it with rate limiting and the sync hub.</summary>
    /// <exception cref="InvalidConfigurationException">A setting is missing or wrong.</exception>
    public WebApplication CreateApplication()
    {
        var app = Build();

        // After the standard pipeline, which has no slot for it. It still sees the endpoint, since the
        // application routes ahead of every middleware it is given, and runs before the endpoint itself.
        app.UseRateLimiter();

        app.MapHub<SyncHub>(SyncHub.Path);

        Log.Information("Ready to serve");

        return app;
    }

    protected override void ConfigureServices(WebApplicationBuilder builder)
    {
        var settings = ServerSettings.FromEnvironment();

        if (!settings.IsValid)
        {
            Log.Error("The configuration is invalid; the server will not start: {Problems}", settings.Problems);

            throw new InvalidConfigurationException(settings.Problems);
        }

        // The end-to-end tests' calendar hosts are read only in their environment (CalendarFeedOptions); the host's own
        // environment, which an argument can name too, is checked again here, so they never reach another.
        if (settings.CalendarFeed.TestHosts.Count > 0
            && !builder.Environment.IsEnvironment(CalendarFeedOptions.TestEnvironment))
        {
            string[] problems =
            [
                $"{CalendarFeedOptions.TestHostsVariable} is for the end-to-end tests only: it is refused outside the " +
                $"{CalendarFeedOptions.TestEnvironment} environment"
            ];
            Log.Error("The configuration is invalid; the server will not start: {Problems}", problems);

            throw new InvalidConfigurationException(problems);
        }

        // The end-to-end tests' fake Moneta is honoured only in their environment (PaymentsOptions), and ignored in any
        // other, so the API key goes nowhere but Moneta. The host's own environment, which an argument can name too, is
        // checked again here: one that contradicts the settings' is refused, as for the calendar hosts.
        if (settings.Payments.TestApiUrl is not null
            && !builder.Environment.IsEnvironment(CalendarFeedOptions.TestEnvironment))
        {
            string[] problems =
            [
                $"{PaymentsOptions.TestApiUrlVariable} is for the end-to-end tests only: it is refused outside the " +
                $"{CalendarFeedOptions.TestEnvironment} environment"
            ];
            Log.Error("The configuration is invalid; the server will not start: {Problems}", problems);

            throw new InvalidConfigurationException(problems);
        }

        if (settings.Payments.TestApiUrlIgnored)
        {
            Log.Warning("{Variable} is for the end-to-end tests only: it is ignored outside the {Environment} environment",
                PaymentsOptions.TestApiUrlVariable, CalendarFeedOptions.TestEnvironment);
        }

        if (settings.Payments.TestApiUrl is not null)
        {
            Log.Warning("The payment provider is reached at the end-to-end tests' fake, not at Moneta");
        }

        if (settings.CalendarFeed.TestHosts.Count > 0)
        {
            Log.Warning("The calendar pass-through reaches {Count} end-to-end test host(s) without checking their network",
                settings.CalendarFeed.TestHosts.Count);
        }

        _settings = settings;

        var metrics = new MetricsOptions(settings.MetricsPort);

        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton<IStartupFilter>(new EdgePipeline(metrics));

        builder.Services.AddPostgreSqlProvider();
        builder.Services.AddDataConfigFromEnvironment<AppDbContext>(DatabaseSettings.Prefix);

        // The query handlers first, so the database's health check is the reports' first, as in the contract.
        builder.Services.AddQueryHandlers();
        builder.Services.AddCommandHandlers();
        builder.Services.AddInfrastructure(settings);

        builder.Services.AddSingleton<InternalHealthEndpoint.Reports>();
        builder.Services.AddMosaicMetrics(metrics);
        builder.Services.AddMosaicRateLimiting(settings.RateLimits);

        builder.Services.AddSignalR();
        builder.Services.AddSingleton<SyncHubConnections>();
        builder.Services.AddSingleton<ILiveConnections, SyncHubLiveConnections>();

        AddAuthentication(builder.Services);
        AddForwardedHeaders(builder.Services, settings);
        AddCors(builder.Services, settings);

        Log.Information(
            "Payments are {Payments}; metrics are {Metrics}",
            settings.Payments.Enabled ? "on" : "off",
            metrics.Enabled ? $"served on port {metrics.Port}" : "off");
    }

    /// <summary>
    ///     Every endpoint asks for a device session's access token unless it is marked anonymous; Util.WebApi's
    ///     <c>AuthenticationMiddleware</c> checks it through <see cref="DeviceSessionTokenValidator" />, the only
    ///     validator registered.
    /// </summary>
    private static void AddAuthentication(IServiceCollection services)
    {
        services.AddSingleton(new TokenAuthenticationOptions { EnableJwt = false });
        services.AddSingleton<ITokenValidator, DeviceSessionTokenValidator>();
    }

    /// <summary>
    ///     Believes <c>X-Forwarded-For</c> and <c>X-Forwarded-Proto</c> from <c>MOSAIC_TRUSTED_PROXIES</c> only.
    ///     Without one, every caller is seen as the proxy's address, so the warning.
    /// </summary>
    private static void AddForwardedHeaders(IServiceCollection services, ServerSettings settings)
    {
        if (settings.TrustedProxies.Count == 0 && settings.TrustedNetworks.Count == 0)
        {
            Log.Warning(
                "No trusted proxy is configured ({Variable}); behind a reverse proxy every caller will be rate " +
                "limited and logged under the proxy's address", ServerSettings.TrustedProxiesVariable);
        }

        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.KnownProxies.Clear();
            options.KnownIPNetworks.Clear();

            foreach (var proxy in settings.TrustedProxies)
            {
                options.KnownProxies.Add(proxy);
            }

            foreach (var network in settings.TrustedNetworks)
            {
                options.KnownIPNetworks.Add(network);
            }
        });
    }

    /// <summary>
    ///     Lets the web version's origins (<c>MOSAIC_CORS_ORIGINS</c>) call the server from the browser. With
    ///     none configured no cross-origin request is allowed, rather than every one.
    /// </summary>
    private void AddCors(IServiceCollection services, ServerSettings settings)
    {
        if (settings.CorsOrigins.Count == 0)
        {
            Log.Warning("No web origin is configured ({Variable}); browsers will refuse every cross-origin request",
                ServerSettings.CorsOriginsVariable);

            return;
        }

        // Credentials for the hub's negotiation, which the browser sends with them; Retry-After so the web
        // version can read how long a 429 asks it to wait.
        services.AddCors(cors => cors.AddPolicy(CorsPolicyName, policy => policy
            .WithOrigins([.. settings.CorsOrigins])
            .AllowAnyMethod()
            .AllowAnyHeader()
            .AllowCredentials()
            .WithExposedHeaders([HeaderNames.RetryAfter, .. ItemHeaders.Exposed])));

        Options.CorsPolicy = CorsPolicyName;
    }
}
