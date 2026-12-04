using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Query.HealthChecks;
using ArturRios.Mosaic.Shared.Health;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Moq;

namespace ArturRios.Mosaic.Query.Tests.HealthChecks;

public class DatabaseHealthCheckTests
{
    [UnitFact]
    public async Task GivenADatabaseThatAnswers_WhenChecked_ThenItIsHealthyAndRequired()
    {
        // Arrange
        var check = new DatabaseHealthCheck(new AsyncFakeRepository<PaddleNotification, long>());

        // Act
        var status = await check.CheckAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HealthStatuses.Healthy, status);
        Assert.Equal("database", check.Name);
        Assert.True(check.IsRequired);
    }

    [UnitFact]
    public async Task GivenADatabaseThatFails_WhenChecked_ThenTheFailureIsThrownForTheReportToCount()
    {
        // Arrange
        var reader = new Mock<IAsyncReadOnlyRepository<PaddleNotification, long>>();
        reader.Setup(r => r.Query()).Throws(new InvalidOperationException("connection refused"));
        var check = new DatabaseHealthCheck(reader.Object);

        // Act
        var checking = () => check.CheckAsync(TestContext.Current.CancellationToken);

        // Assert
        await Assert.ThrowsAsync<InvalidOperationException>(checking);
    }
}
