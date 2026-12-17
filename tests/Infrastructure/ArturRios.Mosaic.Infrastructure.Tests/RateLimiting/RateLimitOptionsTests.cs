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
        Assert.Equal(new RateLimitBudget(120, TimeSpan.FromSeconds(60)), options.BillingEvents);
        Assert.Equal(new RateLimitBudget(120, TimeSpan.FromSeconds(60)), options.Renewal);
        Assert.Equal(new RateLimitBudget(10, TimeSpan.FromSeconds(60)), options.Session);
        Assert.Equal(new RateLimitBudget(120, TimeSpan.FromSeconds(60)), options.Pairing);
        Assert.Equal(new RateLimitBudget(60, TimeSpan.FromSeconds(60)), options.Claim);
        Assert.Equal(new RateLimitBudget(60, TimeSpan.FromSeconds(3600)), options.CalendarFeed);
        Assert.Equal(new RateLimitBudget(20, TimeSpan.FromSeconds(3600)), options.Checkout);
        Assert.Equal(new RateLimitBudget(30, TimeSpan.FromSeconds(3600)), options.PlanChange);
        Assert.Equal(new RateLimitBudget(20, TimeSpan.FromSeconds(3600)), options.Portal);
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
            ["MOSAIC_RATE_LIMIT_BILLING_EVENTS_PERMIT_LIMIT"] = "5",
            ["MOSAIC_RATE_LIMIT_BILLING_EVENTS_WINDOW_SECONDS"] = "6",
            ["MOSAIC_RATE_LIMIT_RENEWAL_PERMIT_LIMIT"] = "7",
            ["MOSAIC_RATE_LIMIT_RENEWAL_WINDOW_SECONDS"] = "8",
            ["MOSAIC_RATE_LIMIT_SESSION_PERMIT_LIMIT"] = "9",
            ["MOSAIC_RATE_LIMIT_SESSION_WINDOW_SECONDS"] = "10",
            ["MOSAIC_RATE_LIMIT_PAIRING_PERMIT_LIMIT"] = "11",
            ["MOSAIC_RATE_LIMIT_PAIRING_WINDOW_SECONDS"] = "12",
            ["MOSAIC_RATE_LIMIT_CLAIM_PERMIT_LIMIT"] = "13",
            ["MOSAIC_RATE_LIMIT_CLAIM_WINDOW_SECONDS"] = "14",
            ["MOSAIC_RATE_LIMIT_CALENDAR_FEED_PERMIT_LIMIT"] = "15",
            ["MOSAIC_RATE_LIMIT_CALENDAR_FEED_WINDOW_SECONDS"] = "16",
            ["MOSAIC_RATE_LIMIT_CHECKOUT_PERMIT_LIMIT"] = "17",
            ["MOSAIC_RATE_LIMIT_CHECKOUT_WINDOW_SECONDS"] = "18",
            ["MOSAIC_RATE_LIMIT_PLAN_CHANGE_PERMIT_LIMIT"] = "19",
            ["MOSAIC_RATE_LIMIT_PLAN_CHANGE_WINDOW_SECONDS"] = "20",
            ["MOSAIC_RATE_LIMIT_PORTAL_PERMIT_LIMIT"] = "21",
            ["MOSAIC_RATE_LIMIT_PORTAL_WINDOW_SECONDS"] = "22"
        });

        // Act
        var options = RateLimitOptions.Read(reader);

        // Assert
        Assert.Equal(new RateLimitBudget(1, TimeSpan.FromSeconds(2)), options.Address);
        Assert.Equal(new RateLimitBudget(3, TimeSpan.FromSeconds(4)), options.Target);
        Assert.Equal(new RateLimitBudget(5, TimeSpan.FromSeconds(6)), options.BillingEvents);
        Assert.Equal(new RateLimitBudget(7, TimeSpan.FromSeconds(8)), options.Renewal);
        Assert.Equal(new RateLimitBudget(9, TimeSpan.FromSeconds(10)), options.Session);
        Assert.Equal(new RateLimitBudget(11, TimeSpan.FromSeconds(12)), options.Pairing);
        Assert.Equal(new RateLimitBudget(13, TimeSpan.FromSeconds(14)), options.Claim);
        Assert.Equal(new RateLimitBudget(15, TimeSpan.FromSeconds(16)), options.CalendarFeed);
        Assert.Equal(new RateLimitBudget(17, TimeSpan.FromSeconds(18)), options.Checkout);
        Assert.Equal(new RateLimitBudget(19, TimeSpan.FromSeconds(20)), options.PlanChange);
        Assert.Equal(new RateLimitBudget(21, TimeSpan.FromSeconds(22)), options.Portal);
    }

    [UnitTheory]
    [InlineData(RateLimitScopes.SessionRenewal, 9)]
    [InlineData(RateLimitScopes.PairingClaim, 7)]
    [InlineData(RateLimitScopes.CalendarFeed, 11)]
    [InlineData(RateLimitScopes.Checkout, 13)]
    [InlineData(RateLimitScopes.PlanChange, 15)]
    [InlineData(RateLimitScopes.Portal, 17)]
    [InlineData("login", 3)]
    [InlineData("password-recovery", 3)]
    public void GivenAScope_WhenItsBudgetIsAsked_ThenARenewalCountsPerSessionAClaimPerPairingAFeedPerAccountAndAnyOtherPerTarget(string scope,
        int permits)
    {
        // Arrange
        var options = new RateLimitOptions
        {
            Target = new RateLimitBudget(3, TimeSpan.FromSeconds(300)),
            Session = new RateLimitBudget(9, TimeSpan.FromSeconds(60)),
            Claim = new RateLimitBudget(7, TimeSpan.FromSeconds(60)),
            CalendarFeed = new RateLimitBudget(11, TimeSpan.FromSeconds(3600)),
            Checkout = new RateLimitBudget(13, TimeSpan.FromSeconds(3600)),
            PlanChange = new RateLimitBudget(15, TimeSpan.FromSeconds(3600)),
            Portal = new RateLimitBudget(17, TimeSpan.FromSeconds(3600))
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
