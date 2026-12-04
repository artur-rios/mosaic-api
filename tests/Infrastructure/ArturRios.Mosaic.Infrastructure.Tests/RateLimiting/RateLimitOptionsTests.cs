using ArturRios.Mosaic.Infrastructure.RateLimiting;
using ArturRios.Mosaic.Infrastructure.Tests.Support;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Infrastructure.Tests.RateLimiting;

public class RateLimitOptionsTests
{
    [UnitFact]
    public void GivenNoRateLimitSetting_WhenRead_ThenTheDocumentedDefaultsApply()
    {
        // Arrange
        var reader = TestSettings.Reader(new Dictionary<string, string?>());

        // Act
        var options = RateLimitOptions.Read(reader);

        // Assert
        Assert.Equal(new RateLimitBudget(20, TimeSpan.FromSeconds(60)), options.Address);
        Assert.Equal(new RateLimitBudget(5, TimeSpan.FromSeconds(300)), options.Target);
        Assert.Equal(new RateLimitBudget(120, TimeSpan.FromSeconds(60)), options.Paddle);
        Assert.Equal(new RateLimitBudget(120, TimeSpan.FromSeconds(60)), options.Renewal);
        Assert.Equal(new RateLimitBudget(10, TimeSpan.FromSeconds(60)), options.Session);
        Assert.Empty(reader.Problems);
    }

    [UnitFact]
    public void GivenEveryRateLimitSetting_WhenRead_ThenEachBudgetTakesItsOwn()
    {
        // Arrange
        var reader = TestSettings.Reader(new Dictionary<string, string?>
        {
            ["MOSAIC_RATE_LIMIT_ADDRESS_PERMIT_LIMIT"] = "1",
            ["MOSAIC_RATE_LIMIT_ADDRESS_WINDOW_SECONDS"] = "2",
            ["MOSAIC_RATE_LIMIT_TARGET_PERMIT_LIMIT"] = "3",
            ["MOSAIC_RATE_LIMIT_TARGET_WINDOW_SECONDS"] = "4",
            ["MOSAIC_RATE_LIMIT_PADDLE_PERMIT_LIMIT"] = "5",
            ["MOSAIC_RATE_LIMIT_PADDLE_WINDOW_SECONDS"] = "6",
            ["MOSAIC_RATE_LIMIT_RENEWAL_PERMIT_LIMIT"] = "7",
            ["MOSAIC_RATE_LIMIT_RENEWAL_WINDOW_SECONDS"] = "8",
            ["MOSAIC_RATE_LIMIT_SESSION_PERMIT_LIMIT"] = "9",
            ["MOSAIC_RATE_LIMIT_SESSION_WINDOW_SECONDS"] = "10"
        });

        // Act
        var options = RateLimitOptions.Read(reader);

        // Assert
        Assert.Equal(new RateLimitBudget(1, TimeSpan.FromSeconds(2)), options.Address);
        Assert.Equal(new RateLimitBudget(3, TimeSpan.FromSeconds(4)), options.Target);
        Assert.Equal(new RateLimitBudget(5, TimeSpan.FromSeconds(6)), options.Paddle);
        Assert.Equal(new RateLimitBudget(7, TimeSpan.FromSeconds(8)), options.Renewal);
        Assert.Equal(new RateLimitBudget(9, TimeSpan.FromSeconds(10)), options.Session);
    }

    [UnitTheory]
    [InlineData(RateLimitScopes.SessionRenewal, 9)]
    [InlineData("login", 3)]
    [InlineData("password-recovery", 3)]
    public void GivenAScope_WhenItsBudgetIsAsked_ThenARenewalCountsPerSessionAndAnyOtherPerTarget(string scope,
        int permits)
    {
        // Arrange
        var options = new RateLimitOptions
        {
            Target = new RateLimitBudget(3, TimeSpan.FromSeconds(300)),
            Session = new RateLimitBudget(9, TimeSpan.FromSeconds(60))
        };

        // Act
        var budget = options.BudgetOf(scope);

        // Assert
        Assert.Equal(permits, budget.PermitLimit);
    }

    [UnitFact]
    public void GivenAZeroPermitLimit_WhenRead_ThenItIsAProblem()
    {
        // Arrange
        var reader = TestSettings.Reader(new Dictionary<string, string?> { ["MOSAIC_RATE_LIMIT_TARGET_PERMIT_LIMIT"] = "0" });

        // Act
        RateLimitOptions.Read(reader);

        // Assert
        Assert.Equal("MOSAIC_RATE_LIMIT_TARGET_PERMIT_LIMIT is not a whole number from 1 to 100000",
            Assert.Single(reader.Problems));
    }
}
