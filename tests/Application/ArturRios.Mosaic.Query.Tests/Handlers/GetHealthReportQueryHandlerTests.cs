using ArturRios.Mosaic.Query.Handlers;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Shared.Health;
using ArturRios.Util.Test.Attributes;
using Microsoft.Extensions.Logging.Abstractions;

namespace ArturRios.Mosaic.Query.Tests.Handlers;

public class GetHealthReportQueryHandlerTests
{
    private sealed class StubCheck(string name, bool required, Func<CancellationToken, Task<string>> check)
        : IServiceHealthCheck
    {
        public StubCheck(string name, bool required, string status)
            : this(name, required, _ => Task.FromResult(status))
        {
        }

        public string Name => name;

        public bool IsRequired => required;

        public Task<string> CheckAsync(CancellationToken cancellationToken) => check(cancellationToken);
    }

    private static GetHealthReportQueryHandler Handler(params IServiceHealthCheck[] checks) =>
        new(checks, TimeProvider.System, NullLogger<GetHealthReportQueryHandler>.Instance);

    [UnitFact]
    public async Task GivenEveryCheckHealthy_WhenTheFullReportIsAsked_ThenTheServerIsHealthyAndEveryCheckListedInOrder()
    {
        // Arrange
        var handler = Handler(
            new StubCheck("database", true, HealthStatuses.Healthy),
            new StubCheck("storage", true, HealthStatuses.Healthy),
            new StubCheck("heimdall", false, HealthStatuses.Healthy));

        // Act
        var output = await handler.HandleAsync(new GetHealthReportQuery { IncludeOptional = true });

        // Assert
        Assert.Equal(HealthStatuses.Healthy, output.Data!.Status);
        Assert.Equal(["database", "storage", "heimdall"], output.Data.Checks.Select(check => check.Name));
        Assert.All(output.Data.Checks, check => Assert.True(check.Duration >= TimeSpan.Zero));
    }

    [UnitFact]
    public async Task GivenOptionalChecks_WhenThePublicReportIsAsked_ThenOnlyTheRequiredOnesRun()
    {
        // Arrange
        var ran = false;
        var handler = Handler(
            new StubCheck("database", true, HealthStatuses.Healthy),
            new StubCheck("heimdall", false, _ =>
            {
                ran = true;

                return Task.FromResult(HealthStatuses.Unhealthy);
            }));

        // Act
        var output = await handler.HandleAsync(new GetHealthReportQuery { IncludeOptional = false });

        // Assert
        Assert.False(ran);
        Assert.Equal(HealthStatuses.Healthy, output.Data!.Status);
        Assert.Equal("database", Assert.Single(output.Data.Checks).Name);
    }

    [UnitFact]
    public async Task GivenHeimdallDown_WhenTheFullReportIsAsked_ThenTheServerIsDegradedNotUnhealthy()
    {
        // Arrange
        var handler = Handler(
            new StubCheck("database", true, HealthStatuses.Healthy),
            new StubCheck("heimdall", false, HealthStatuses.Unhealthy));

        // Act
        var output = await handler.HandleAsync(new GetHealthReportQuery { IncludeOptional = true });

        // Assert
        Assert.Equal(HealthStatuses.Degraded, output.Data!.Status);
    }

    [UnitFact]
    public async Task GivenARequiredCheckFailing_WhenTheReportIsAsked_ThenTheServerIsUnhealthy()
    {
        // Arrange
        var handler = Handler(
            new StubCheck("database", true, HealthStatuses.Unhealthy),
            new StubCheck("storage", true, HealthStatuses.Healthy));

        // Act
        var output = await handler.HandleAsync(new GetHealthReportQuery());

        // Assert
        Assert.Equal(HealthStatuses.Unhealthy, output.Data!.Status);
    }

    [UnitFact]
    public async Task GivenACheckThatThrows_WhenTheReportIsAsked_ThenThatCheckIsUnhealthy()
    {
        // Arrange
        var handler = Handler(new StubCheck("database", true,
            _ => throw new InvalidOperationException("connection refused")));

        // Act
        var output = await handler.HandleAsync(new GetHealthReportQuery());

        // Assert
        Assert.Equal(HealthStatuses.Unhealthy, Assert.Single(output.Data!.Checks).Status);
        Assert.Equal(HealthStatuses.Unhealthy, output.Data.Status);
    }

    [UnitFact]
    public async Task GivenACheckThatNeverAnswersAndIgnoresCancellation_WhenTheReportIsAsked_ThenItEndsAtTheDeadlineAsUnhealthy()
    {
        // Arrange
        var never = new TaskCompletionSource<string>();
        var handler = Handler(
            new StubCheck("heimdall", false, _ => never.Task),
            new StubCheck("database", true, HealthStatuses.Healthy));

        // Act
        var output = await handler.HandleAsync(new GetHealthReportQuery { IncludeOptional = true },
            TestContext.Current.CancellationToken);

        // Assert
        var heimdall = output.Data!.Checks.Single(check => check.Name == "heimdall");
        Assert.Equal(HealthStatuses.Unhealthy, heimdall.Status);
        Assert.True(heimdall.Duration >= GetHealthReportQueryHandler.CheckTimeout - TimeSpan.FromMilliseconds(100));
        Assert.Equal(HealthStatuses.Degraded, output.Data.Status);
    }

    [UnitTheory]
    [InlineData(HealthStatuses.Healthy, HealthStatuses.Healthy, HealthStatuses.Healthy)]
    [InlineData(HealthStatuses.Healthy, HealthStatuses.Degraded, HealthStatuses.Degraded)]
    [InlineData(HealthStatuses.Degraded, HealthStatuses.Healthy, HealthStatuses.Unhealthy)]
    [InlineData(HealthStatuses.Unhealthy, HealthStatuses.Unhealthy, HealthStatuses.Unhealthy)]
    public void GivenARequiredAndAnOptionalStatus_WhenAggregated_ThenTheServerStatusFollowsTheContract(
        string required, string optional, string expected)
    {
        // Arrange
        (bool, string)[] results = [(true, required), (false, optional)];

        // Act
        var status = GetHealthReportQueryHandler.Aggregate(results);

        // Assert
        Assert.Equal(expected, status);
    }
}
