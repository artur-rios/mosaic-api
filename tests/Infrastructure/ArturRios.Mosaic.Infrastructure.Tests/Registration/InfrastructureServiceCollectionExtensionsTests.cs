using System.Net;
using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Infrastructure.CalendarFeeds;
using ArturRios.Mosaic.Infrastructure.Configuration;
using ArturRios.Mosaic.Infrastructure.Heimdall;
using ArturRios.Mosaic.Infrastructure.Jobs;
using ArturRios.Mosaic.Infrastructure.Paddle;
using ArturRios.Mosaic.Infrastructure.Registration;
using ArturRios.Mosaic.Infrastructure.Storage;
using ArturRios.Mosaic.Infrastructure.Sync;
using ArturRios.Mosaic.Infrastructure.Tests.Support;
using ArturRios.Mosaic.Shared.Accounts;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Calendar;
using ArturRios.Mosaic.Shared.Health;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Mosaic.Shared.Jobs;
using ArturRios.Mosaic.Shared.Payments;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Mosaic.Shared.Security;
using ArturRios.Mosaic.Shared.Storage;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;

namespace ArturRios.Mosaic.Infrastructure.Tests.Registration;

/// <summary>Functional: the registration creates the storage directory on the real file system.</summary>
public sealed class InfrastructureServiceCollectionExtensionsTests : IDisposable
{
    private readonly string _storage = Path.Combine(Path.GetTempPath(), $"mosaic-registration-tests-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_storage))
        {
            Directory.Delete(_storage, recursive: true);
        }
    }

    private ServiceProvider Build(Dictionary<string, string?> values)
    {
        values["MOSAIC_STORAGE_PATH"] = _storage;
        var settings = TestSettings.Read(values).EnsureValid();

        var services = new ServiceCollection();
        services.AddLogging();

        // The server's data provider registers the repositories (Startup); the registration only uses them.
        services.AddScoped<IAsyncRepository<Subscription, long>, AsyncFakeRepository<Subscription, long>>();
        services.AddScoped<IAsyncReadOnlyRepository<Subscription, long>, AsyncFakeRepository<Subscription, long>>();
        // The web host registers the sync hub's live connections, which the downgrade warning tells (UC-73 AF-03).
        services.AddSingleton(Mock.Of<ILiveConnections>());
        services.AddInfrastructure(settings);

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    private static T Innermost<T>(HttpMessageHandler handler) where T : HttpMessageHandler
    {
        while (handler is DelegatingHandler delegating)
        {
            handler = delegating.InnerHandler!;
        }

        return Assert.IsType<T>(handler);
    }

    private static IEnumerable<HttpMessageHandler> Chain(HttpMessageHandler handler)
    {
        for (var current = handler; current is not null; current = (current as DelegatingHandler)?.InnerHandler)
        {
            yield return current;
        }
    }

    [FunctionalFact]
    public void GivenSettingsWithoutPayments_WhenTheInfrastructureIsAdded_ThenEverythingButPaddleResolves()
    {
        // Arrange
        var values = TestSettings.Valid();

        // Act
        using var provider = Build(values);
        using var scope = provider.CreateScope();

        // Assert
        Assert.True(Directory.Exists(_storage));
        Assert.NotNull(provider.GetRequiredService<IContentStorage>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IHeimdallClient>());
        Assert.NotNull(provider.GetRequiredService<IAccessTokenIssuer>());
        Assert.NotNull(provider.GetRequiredService<IRenewalTokenIssuer>());
        Assert.NotNull(provider.GetRequiredService<IHeimdallTokenReader>());
        Assert.IsType<UncheckedIdentityStatusChecker>(provider.GetRequiredService<IIdentityStatusChecker>());
        Assert.IsType<UnrelayedGoogleSignOut>(provider.GetRequiredService<IGoogleSignOutRelay>());
        Assert.IsType<NoSubscriptionCanceller>(provider.GetRequiredService<ISubscriptionCanceller>());
        Assert.IsType<VolumeAccountContentEraser>(provider.GetRequiredService<IAccountContentEraser>());
        Assert.IsType<ConfiguredUploadAllowance>(provider.GetRequiredService<IUploadAllowance>());
        Assert.NotNull(provider.GetRequiredService<ITargetRateLimiter>());
        Assert.NotNull(provider.GetRequiredService<IPaddleSignatureVerifier>());
        Assert.IsType<CalendarFeedFetcher>(provider.GetRequiredService<ICalendarFeedFetcher>());
        Assert.Equal(AccountLimits.Unlimited, provider.GetRequiredService<AccountLimits>());
        Assert.IsType<NoPaddleClient>(scope.ServiceProvider.GetRequiredService<IPaddleClient>());
        Assert.Same(PaddleCheckoutSettings.None, provider.GetRequiredService<PaddleCheckoutSettings>());
        Assert.Same(TimeProvider.System, provider.GetRequiredService<TimeProvider>());
        Assert.Equal(["storage", "heimdall"],
            scope.ServiceProvider.GetServices<IServiceHealthCheck>().Select(check => check.Name));
        Assert.Equal(5, scope.ServiceProvider.GetServices<IDailyJob>().Count());
        Assert.IsType<PaddleScheduledChangeNotice>(scope.ServiceProvider.GetRequiredService<IScheduledChangeNotice>());
        Assert.Equal(TrashSettings.Default, provider.GetRequiredService<TrashSettings>());
        Assert.Equal(SubscriptionSettings.Default, provider.GetRequiredService<SubscriptionSettings>());
        Assert.Empty(provider.GetRequiredService<PaddlePrices>().ById);
        Assert.IsType<DailyJobScheduler>(Assert.Single(provider.GetServices<IHostedService>()));
    }

    [FunctionalFact]
    public void GivenTheHeimdallClient_WhenItsTransportIsBuilt_ThenItFollowsNoRedirectAndHasTheBounds()
    {
        // Arrange
        using var provider = Build(TestSettings.Valid());
        var factory = provider.GetRequiredService<IHttpClientFactory>();
        var handlers = provider.GetRequiredService<IHttpMessageHandlerFactory>();

        // Act
        var client = factory.CreateClient(InfrastructureServiceCollectionExtensions.HeimdallClientName);
        var transport = Innermost<SocketsHttpHandler>(handlers.CreateHandler(InfrastructureServiceCollectionExtensions.HeimdallClientName));

        // Assert
        Assert.False(transport.AllowAutoRedirect);
        Assert.Equal(new Uri("http://heimdall.test/base/"), client.BaseAddress);
        Assert.Equal(TimeSpan.FromSeconds(10), client.Timeout);
        Assert.Contains(Chain(handlers.CreateHandler(InfrastructureServiceCollectionExtensions.HeimdallClientName)),
            handler => handler is HeimdallCallerHeadersHandler);
    }

    [FunctionalFact]
    public void GivenTheCalendarFeedClient_WhenItsTransportIsBuilt_ThenItConnectsOnlyThroughTheAddressCheckAndNoProxy()
    {
        // Arrange
        using var provider = Build(TestSettings.Valid());
        var factory = provider.GetRequiredService<IHttpClientFactory>();
        var handlers = provider.GetRequiredService<IHttpMessageHandlerFactory>();

        // Act
        var client = factory.CreateClient(CalendarFeedFetcher.HttpClientName);
        var transport = Innermost<SocketsHttpHandler>(handlers.CreateHandler(CalendarFeedFetcher.HttpClientName));

        // Assert
        Assert.False(transport.AllowAutoRedirect);
        Assert.False(transport.UseProxy);
        Assert.False(transport.UseCookies);
        Assert.Equal(DecompressionMethods.All, transport.AutomaticDecompression);
        Assert.NotNull(transport.ConnectCallback);
        Assert.Equal(Timeout.InfiniteTimeSpan, client.Timeout);
        Assert.Equal(CalendarFeedOptions.Default.MaxBytes, provider.GetRequiredService<CalendarFeedOptions>().MaxBytes);
    }

    [FunctionalFact]
    public void GivenHeimdallsKeySet_WhenItsTransportIsBuilt_ThenItFollowsNoRedirectAndSendsNoCallerHeaders()
    {
        // Arrange
        var values = TestSettings.Valid();
        values["MOSAIC_HEIMDALL_CALLER_KEY"] = TestSettings.CallerKey;
        using var provider = Build(values);
        var handlers = provider.GetRequiredService<IHttpMessageHandlerFactory>();

        // Act
        var handler = handlers.CreateHandler(HeimdallJwks.HttpClientName);

        // Assert
        Assert.False(Innermost<SocketsHttpHandler>(handler).AllowAutoRedirect);
        Assert.DoesNotContain(Chain(handler), current => current is HeimdallCallerHeadersHandler);
    }

    [FunctionalFact]
    public void GivenPaymentsOn_WhenThePaddleClientIsBuilt_ThenItUsesTheSandboxWithTheKeyAndFollowsNoRedirect()
    {
        // Arrange
        using var provider = Build(TestSettings.WithPayments());
        var factory = provider.GetRequiredService<IHttpClientFactory>();
        var handlers = provider.GetRequiredService<IHttpMessageHandlerFactory>();
        using var scope = provider.CreateScope();

        // Act
        var client = factory.CreateClient(InfrastructureServiceCollectionExtensions.PaddleClientName);
        var transport = Innermost<SocketsHttpHandler>(handlers.CreateHandler(InfrastructureServiceCollectionExtensions.PaddleClientName));

        // Assert
        Assert.False(transport.AllowAutoRedirect);
        Assert.Equal(new Uri("https://sandbox-api.paddle.com/"), client.BaseAddress);
        Assert.Equal("Bearer", client.DefaultRequestHeaders.Authorization!.Scheme);
        Assert.Equal(TestSettings.ApiKey, client.DefaultRequestHeaders.Authorization.Parameter);
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IPaddleClient>());
        Assert.Contains("paddle", scope.ServiceProvider.GetServices<IServiceHealthCheck>().Select(check => check.Name));
    }

    [FunctionalFact]
    public void GivenPaymentsOn_WhenTheInfrastructureIsAdded_ThenSubscriptionsDecideUploadsAndPaddleCancelsThem()
    {
        // Arrange
        using var provider = Build(TestSettings.WithPayments());
        using var scope = provider.CreateScope();

        // Act
        var allowance = scope.ServiceProvider.GetRequiredService<IUploadAllowance>();
        var canceller = scope.ServiceProvider.GetRequiredService<ISubscriptionCanceller>();
        var prices = provider.GetRequiredService<PaddlePrices>();

        // Assert
        Assert.IsType<SubscriptionUploadAllowance>(allowance);
        Assert.IsType<PaddleSubscriptionCanceller>(canceller);
        Assert.Equal(6, prices.ById.Count);
        Assert.Equal(new PlanChoice(Plan.SyncPlus, BillingPeriod.Yearly), prices.ById["pri_unit_syncplus_yearly"]);
        Assert.Equal(new PaddleCheckoutSettings("sandbox", TestSettings.ClientToken),
            provider.GetRequiredService<PaddleCheckoutSettings>());
        Assert.IsType<PaddleClient>(scope.ServiceProvider.GetRequiredService<IPaddleClient>());
    }

    [FunctionalFact]
    public void GivenAClockAlreadyRegistered_WhenTheInfrastructureIsAdded_ThenThatClockIsKept()
    {
        // Arrange
        var values = TestSettings.Valid();
        values["MOSAIC_STORAGE_PATH"] = _storage;
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(clock);

        // Act
        services.AddInfrastructure(TestSettings.Read(values));

        // Assert
        using var provider = services.BuildServiceProvider();
        Assert.Same(clock, provider.GetRequiredService<TimeProvider>());
    }
}
