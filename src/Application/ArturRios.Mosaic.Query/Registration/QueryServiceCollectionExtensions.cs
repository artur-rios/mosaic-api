using ArturRios.Mediator.Query;
using ArturRios.Mediator.Query.Interfaces;
using ArturRios.Mosaic.Query.Handlers;
using ArturRios.Mosaic.Query.HealthChecks;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Health;
using Microsoft.Extensions.DependencyInjection;

namespace ArturRios.Mosaic.Query.Registration;

public static class QueryServiceCollectionExtensions
{
    /// <summary>Registers the query mediator, the query handlers and the database health check.</summary>
    public static IServiceCollection AddQueryHandlers(this IServiceCollection services)
    {
        services.AddScoped<QueryMediator>();

        services.AddScoped<IServiceHealthCheck, DatabaseHealthCheck>();
        services.AddScoped<IQueryHandlerAsync<GetHealthReportQuery, HealthReportQueryOutput>, GetHealthReportQueryHandler>();
        services.AddScoped<IQueryHandlerAsync<CheckInvitationQuery, CheckInvitationQueryOutput>, CheckInvitationQueryHandler>();
        services.AddScoped<IQueryHandlerAsync<GetAccountQuery, AccountQueryOutput>, GetAccountQueryHandler>();
        services.AddScoped<IQueryHandlerAsync<GetVaultQuery, VaultQueryOutput>, GetVaultQueryHandler>();
        services.AddScoped<IQueryHandlerAsync<GetContentKeysQuery, ContentKeysQueryOutput>, GetContentKeysQueryHandler>();
        services.AddScoped<IQueryHandlerAsync<GetPairingQuery, PairingQueryOutput>, GetPairingQueryHandler>();
        services.AddScoped<IQueryHandlerAsync<GetDevicesQuery, DevicesQueryOutput>, GetDevicesQueryHandler>();
        services.AddScoped<IQueryHandlerAsync<GetChangesQuery, ChangesQueryOutput>, GetChangesQueryHandler>();
        services.AddScoped<IQueryHandlerAsync<GetItemContentQuery, ItemContentQueryOutput>, GetItemContentQueryHandler>();

        return services;
    }
}
