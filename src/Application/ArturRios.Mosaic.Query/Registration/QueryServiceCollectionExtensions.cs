using ArturRios.Mediator.Query;
using ArturRios.Mediator.Query.Interfaces;
using ArturRios.Mosaic.Query.Handlers;
using ArturRios.Mosaic.Query.HealthChecks;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Query.Sync;
using ArturRios.Mosaic.Shared.Health;
using ArturRios.Mosaic.Shared.Sync;
using Microsoft.Extensions.DependencyInjection;

namespace ArturRios.Mosaic.Query.Registration;

public static class QueryServiceCollectionExtensions
{
    /// <summary>
    ///     Registers the query mediator, the query handlers, the database health check, and
    ///     <see cref="IExpiredTrashFinder" />, which the daily purge (UC-53) finds its items with.
    /// </summary>
    public static IServiceCollection AddQueryHandlers(this IServiceCollection services)
    {
        services.AddScoped<QueryMediator>();

        services.AddScoped<IServiceHealthCheck, DatabaseHealthCheck>();
        services.AddScoped<IQueryHandlerAsync<GetHealthReportQuery, HealthReportQueryOutput>, GetHealthReportQueryHandler>();
        services.AddScoped<IQueryHandlerAsync<CheckInvitationQuery, CheckInvitationQueryOutput>, CheckInvitationQueryHandler>();
        services.AddScoped<IQueryHandlerAsync<GetAccountQuery, AccountQueryOutput>, GetAccountQueryHandler>();
        services.AddScoped<IQueryHandlerAsync<GetSubscriptionQuery, SubscriptionQueryOutput>, GetSubscriptionQueryHandler>();
        services.AddScoped<IQueryHandlerAsync<PreviewPlanChangeQuery, PreviewPlanChangeQueryOutput>,
            PreviewPlanChangeQueryHandler>();
        services.AddScoped<IQueryHandlerAsync<GetVaultQuery, VaultQueryOutput>, GetVaultQueryHandler>();
        services.AddScoped<IQueryHandlerAsync<GetVaultMoveQuery, VaultMoveQueryOutput>, GetVaultMoveQueryHandler>();
        services.AddScoped<IQueryHandlerAsync<GetContentKeysQuery, ContentKeysQueryOutput>, GetContentKeysQueryHandler>();
        services.AddScoped<IQueryHandlerAsync<GetPairingQuery, PairingQueryOutput>, GetPairingQueryHandler>();
        services.AddScoped<IQueryHandlerAsync<GetDevicesQuery, DevicesQueryOutput>, GetDevicesQueryHandler>();
        services.AddScoped<IQueryHandlerAsync<GetChangesQuery, ChangesQueryOutput>, GetChangesQueryHandler>();
        services.AddScoped<IQueryHandlerAsync<GetItemContentQuery, ItemContentQueryOutput>, GetItemContentQueryHandler>();
        services.AddScoped<IQueryHandlerAsync<FetchCalendarFeedQuery, CalendarFeedQueryOutput>, FetchCalendarFeedQueryHandler>();
        services.AddScoped<IQueryHandlerAsync<GetServerQuery, ServerQueryOutput>, GetServerQueryHandler>();
        services.AddScoped<IExpiredTrashFinder, ExpiredTrashFinder>();

        return services;
    }
}
