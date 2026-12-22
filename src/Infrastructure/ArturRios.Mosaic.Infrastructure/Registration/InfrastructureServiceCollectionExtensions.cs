using System.Net;
using System.Net.Http.Headers;
using ArturRios.Billing;
using ArturRios.Billing.Moneta.Registration;
using ArturRios.Jwt;
using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Scheduling;
using ArturRios.Mosaic.Infrastructure.Billing;
using ArturRios.Mosaic.Infrastructure.CalendarFeeds;
using ArturRios.Mosaic.Infrastructure.Configuration;
using ArturRios.Mosaic.Infrastructure.Heimdall;
using ArturRios.Mosaic.Infrastructure.Jobs;
using ArturRios.Mosaic.Infrastructure.RateLimiting;
using ArturRios.Mosaic.Infrastructure.Security;
using ArturRios.Mosaic.Infrastructure.Storage;
using ArturRios.Mosaic.Infrastructure.Sync;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Calendar;
using ArturRios.Mosaic.Shared.Health;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Mosaic.Shared.Jobs;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Mosaic.Shared.Security;
using ArturRios.Mosaic.Shared.Storage;
using ArturRios.Mosaic.Shared.Sync;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ArturRios.Mosaic.Infrastructure.Registration;

public static class InfrastructureServiceCollectionExtensions
{
    /// <summary>The name of the <see cref="HttpClient" /> that reaches Heimdall.</summary>
    public const string HeimdallClientName = "heimdall";

    /// <summary>
    ///     Registers what the server reaches outside itself: the storage volume, Heimdall, the payment provider (with
    ///     payments on), the calendar providers, the device sessions' tokens, the per-target rate limiter and the daily jobs, from
    ///     settings that
    ///     <see cref="ServerSettings.EnsureValid" /> has passed.
    /// </summary>
    /// <remarks>
    ///     The server's clock is <see cref="TimeProvider.System" /> unless one is registered already, which is
    ///     how the tests set their own.
    /// </remarks>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, ServerSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        services.TryAddSingleton(TimeProvider.System);

        services.AddContentStorage(settings.Storage);
        services.AddHeimdall(settings.Heimdall);
        services.AddPayments(settings.Payments);
        services.AddCalendarFeeds(settings.CalendarFeed);
        services.AddDeviceSessions(settings.DeviceSessions);
        services.AddTargetRateLimiting(settings.RateLimits);
        services.AddSingleton(settings.AccountLimits);
        services.AddSingleton(settings.Subscriptions);
        services.AddSingleton(settings.Pairings);
        services.AddSingleton(settings.Trash);
        services.AddDailyJobs();

        return services;
    }

    private static void AddContentStorage(this IServiceCollection services, StorageOptions options)
    {
        var storage = new VolumeContentStorage(options);
        storage.EnsureRootExists();

        services.AddSingleton(options);
        services.AddSingleton(storage);
        services.AddSingleton<IContentStorage>(storage);
        services.AddScoped<IServiceHealthCheck, StorageHealthCheck>();

        services.AddSingleton<IAccountContentEraser, VolumeAccountContentEraser>();
    }

    private static void AddHeimdall(this IServiceCollection services, HeimdallOptions options)
    {
        services.AddSingleton(options);
        services.AddHttpContextAccessor();
        services.AddTransient<HeimdallCallerHeadersHandler>();

        services.AddHttpClient<IHeimdallClient, HeimdallClient>(HeimdallClientName, client =>
            {
                client.BaseAddress = options.BaseUrl;
                client.Timeout = HeimdallOptions.Timeout;
            })
            .ConfigurePrimaryHttpMessageHandler(CreateHandler)
            .AddHttpMessageHandler<HeimdallCallerHeadersHandler>()
            .RemoveAllLoggers();

        // The key set is public: fetched without caller headers, under the fetch's own timeout.
        services.AddHttpClient(HeimdallJwks.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(CreateHandler)
            .RemoveAllLoggers();
        services.AddSingleton<HeimdallJwks>();
        services.AddSingleton<IHeimdallTokenReader, HeimdallTokenReader>();

        // Until Heimdall offers an identity-status endpoint for applications, renewal does not re-check the
        // identity (UC-05 step 2): see UncheckedIdentityStatusChecker.
        services.AddSingleton<IIdentityStatusChecker, UncheckedIdentityStatusChecker>();

        // Heimdall's Google sign-out needs the person token Mosaic lets go of after sign-in, and revokes nothing under
        // its stateless tokens: signing out relays nothing yet (UC-06 step 2). See UnrelayedGoogleSignOut.
        services.AddSingleton<IGoogleSignOutRelay, UnrelayedGoogleSignOut>();

        services.AddScoped<IServiceHealthCheck, HeimdallHealthCheck>();
    }

    private static void AddPayments(this IServiceCollection services, PaymentsOptions payments)
    {
        services.AddSingleton(payments);

        if (payments.Moneta is not { } moneta)
        {
            // Without payments no account has a subscription: uploads are held to the configured limits, a closure has
            // nothing to cancel, nothing is sold, and the provider is never called.
            services.AddSingleton<IUploadAllowance, ConfiguredUploadAllowance>();
            services.AddSingleton<ISubscriptionCanceller, NoSubscriptionCanceller>();
            services.AddSingleton<IPlanPrices, NoPlanPrices>();
            services.AddNullBilling();

            return;
        }

        // With payments, the account's subscription decides its uploads and limits (FR-BL-02), the provider is asked to
        // cancel a subscription whose account closes, and its prices are read through a cache.
        services.AddScoped<IUploadAllowance, SubscriptionUploadAllowance>();
        services.AddScoped<ISubscriptionCanceller, BillingSubscriptionCanceller>();
        services.AddSingleton<IPlanPrices, CachedPlanPrices>();
        services.AddMonetaBilling(moneta, PaymentsOptions.Registration);

        var client = services.AddHttpClient(MonetaBillingRegistration.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(CreateHandler);

        if (payments.TestApiUrl is { } testApi)
        {
            client.AddHttpMessageHandler(() => new MonetaTestApiHandler(testApi));
        }

        services.AddScoped<IServiceHealthCheck, BillingHealthCheck>();
    }

    /// <summary>
    ///     The calendar pass-through (UC-43): its own client, which connects only through <see cref="PublicAddressConnector" />,
    ///     follows redirects itself (CalendarFeedFetcher counts and checks them), never through a proxy, with no cookie, and
    ///     with no request logging, which would write the feed's address (NFR-10). The fetcher bounds each fetch's time, so
    ///     the client has none of its own.
    /// </summary>
    private static void AddCalendarFeeds(this IServiceCollection services, CalendarFeedOptions options)
    {
        services.AddSingleton(options);
        services.TryAddSingleton<IHostAddressResolver, DnsHostAddressResolver>();
        services.AddSingleton(provider => new PublicAddressConnector(
            provider.GetRequiredService<IHostAddressResolver>(), options));
        services.AddSingleton<ICalendarFeedFetcher, CalendarFeedFetcher>();

        services.AddHttpClient(CalendarFeedFetcher.HttpClientName, client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(provider => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
                UseCookies = false,
                AutomaticDecompression = DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(1),
                ConnectCallback = provider.GetRequiredService<PublicAddressConnector>().ConnectAsync
            })
            .RemoveAllLoggers();
    }

    private static void AddDeviceSessions(this IServiceCollection services, DeviceSessionOptions options)
    {
        services.AddSingleton(options);
        services.AddSingleton(provider => new JwtHandler(provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<AccessTokenReader>();
        services.AddSingleton<IAccessTokenIssuer, JwtAccessTokenIssuer>();
        services.AddSingleton<IRenewalTokenIssuer, RenewalTokenIssuer>();
    }

    private static void AddTargetRateLimiting(this IServiceCollection services, RateLimitOptions options)
    {
        services.AddSingleton(options);
        services.AddSingleton<ITargetRateLimiter, TargetRateLimiter>();
    }

    private static void AddDailyJobs(this IServiceCollection services)
    {
        services.TryAddSingleton(DailySchedule.Default);

        services.AddScoped<IDailyJob, TrashPurgeJob>();
        services.AddScoped<IDailyJob, SubscriptionEndJob>();
        services.AddScoped<IDailyJob, DowngradeWarningJob>();
        services.AddScoped<IDailyJob, EndedVaultDeletionJob>();

        services.AddHostedService<DailyJobScheduler>();
    }

    /// <summary>
    ///     The transport of the outside services' clients: redirects are never followed, so an answer can never
    ///     send a request, and the credentials it carries, somewhere else.
    /// </summary>
    private static HttpMessageHandler CreateHandler() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    };
}
