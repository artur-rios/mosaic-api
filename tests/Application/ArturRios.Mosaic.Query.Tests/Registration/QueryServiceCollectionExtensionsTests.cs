using ArturRios.Mediator.Query;
using ArturRios.Mediator.Query.Interfaces;
using ArturRios.Mosaic.Query.Handlers;
using ArturRios.Mosaic.Query.HealthChecks;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Query.Registration;
using ArturRios.Mosaic.Query.Sync;
using ArturRios.Mosaic.Shared.Health;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Util.Test.Attributes;
using Microsoft.Extensions.DependencyInjection;

namespace ArturRios.Mosaic.Query.Tests.Registration;

public class QueryServiceCollectionExtensionsTests
{
    [UnitFact]
    public void GivenAnEmptyContainer_WhenTheQueryHandlersAreAdded_ThenTheMediatorHandlerAndDatabaseCheckAreRegistered()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        services.AddQueryHandlers();

        // Assert
        Assert.Contains(services, d => d.ServiceType == typeof(QueryMediator));
        Assert.Contains(services, d => d.ServiceType == typeof(IQueryHandlerAsync<GetHealthReportQuery, HealthReportQueryOutput>));
        Assert.Contains(services, d => d.ServiceType == typeof(IQueryHandlerAsync<CheckInvitationQuery, CheckInvitationQueryOutput>)
                                       && d.ImplementationType == typeof(CheckInvitationQueryHandler));
        Assert.Contains(services, d => d.ServiceType == typeof(IQueryHandlerAsync<GetAccountQuery, AccountQueryOutput>)
                                       && d.ImplementationType == typeof(GetAccountQueryHandler));
        Assert.Contains(services, d => d.ServiceType == typeof(IQueryHandlerAsync<GetVaultQuery, VaultQueryOutput>)
                                       && d.ImplementationType == typeof(GetVaultQueryHandler));
        Assert.Contains(services, d => d.ServiceType == typeof(IQueryHandlerAsync<GetContentKeysQuery, ContentKeysQueryOutput>)
                                       && d.ImplementationType == typeof(GetContentKeysQueryHandler));
        Assert.Contains(services, d => d.ServiceType == typeof(IQueryHandlerAsync<GetServerQuery, ServerQueryOutput>)
                                       && d.ImplementationType == typeof(GetServerQueryHandler));
        Assert.Contains(services, d => d.ServiceType == typeof(IServiceHealthCheck)
                                       && d.ImplementationType == typeof(DatabaseHealthCheck));
        Assert.Contains(services, d => d.ServiceType == typeof(IExpiredTrashFinder)
                                       && d.ImplementationType == typeof(ExpiredTrashFinder));
    }
}
