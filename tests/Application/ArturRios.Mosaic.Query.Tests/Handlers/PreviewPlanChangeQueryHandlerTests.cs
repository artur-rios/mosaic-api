using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Query.Handlers;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Shared.Accounts;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ArturRios.Mosaic.Query.Tests.Handlers;

public class PreviewPlanChangeQueryHandlerTests
{
    private const string SubscriptionId = "c4a1d2e3-0000-4000-8000-0000000000b1";

    private static readonly DateTimeOffset s_now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset s_renewal = s_now.AddDays(20);

    private readonly AsyncFakeRepository<Account, long> _accounts = new();
    private readonly AsyncFakeRepository<Subscription, long> _subscriptions = new();
    private readonly Mock<IPlanPrices> _prices = new();

    public PreviewPlanChangeQueryHandlerTests() =>
        _prices.Setup(x => x.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            new PlanPrice(new PlanChoice(Plan.SyncPro, BillingPeriod.Monthly),
                [new PriceAmountView("BRL", 7490), new PriceAmountView("USD", 1500)]),
            new PlanPrice(new PlanChoice(Plan.SyncPro, BillingPeriod.Yearly), [new PriceAmountView("USD", 15000)])
        ]);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private PreviewPlanChangeQueryHandler CreateHandler(bool payments = true) =>
        new(new AccountLimits(payments, null), _prices.Object, _accounts, _subscriptions, new FakeTimeProvider(s_now));

    private async Task<Account> PaidAsync(long storedBytes = 0)
    {
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-40));
        account.StoredBytes = storedBytes;
        await _accounts.CreateAsync(account, Token);
        await _subscriptions.CreateAsync(new Subscription
        {
            AccountId = account.Id,
            Source = SubscriptionSource.Paid,
            Plan = Plan.SyncPlus,
            Period = BillingPeriod.Monthly,
            Status = SubscriptionStatus.Active,
            ProviderSubscriptionId = SubscriptionId,
            CurrentPeriodEndsAt = s_renewal,
            UpdatedAt = s_now
        }, Token);

        return account;
    }

    private static PreviewPlanChangeQuery Query(Account account, string plan, string period = "Monthly",
        DeviceKind kind = DeviceKind.Full) =>
        new() { AccountId = account.PublicId, DeviceKind = kind, Plan = plan, Period = period };

    [UnitFact]
    public async Task GivenAnUpgrade_WhenPreviewed_ThenItSaysItAppliesNowWithTheCataloguesPrice()
    {
        // Arrange
        var account = await PaidAsync();

        // Act
        var output = await CreateHandler().HandleAsync(Query(account, "SyncPro"), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([SubscriptionMessages.PlanChangePreviewed], output.Messages);
        Assert.Equal("SyncPro", output.Data!.Plan);
        Assert.Equal("Monthly", output.Data.Period);
        Assert.Equal("Now", output.Data.When);
        Assert.Null(output.Data.EffectiveAt);
        Assert.Equal("Monthly", output.Data.Price!.Period);
        Assert.Equal(["BRL", "USD"], output.Data.Price.Amounts.Select(amount => amount.Currency));
        Assert.Equal([7490L, 1500L], output.Data.Price.Amounts.Select(amount => amount.Amount));
    }

    [UnitFact]
    public async Task GivenADowngrade_WhenPreviewed_ThenItSaysItAppliesAtTheRenewal()
    {
        // Arrange
        var account = await PaidAsync();

        // Act
        var output = await CreateHandler().HandleAsync(Query(account, "Sync"), Token);

        // Assert
        Assert.Equal("Renewal", output.Data!.When);
        Assert.Equal(s_renewal, output.Data.EffectiveAt);
        Assert.Null(output.Data.Price);
    }

    [UnitFact]
    public async Task GivenDataOverTheSmallerPlan_WhenPreviewed_ThenItIsRefusedWithHowMuchToDeleteWithoutThePrices()
    {
        // Arrange
        var account = await PaidAsync(storedBytes: 1024L * 1024 * 1024 + 7);

        // Act
        var output = await CreateHandler().HandleAsync(Query(account, "Sync"), Token);

        // Assert
        Assert.Equal([SubscriptionMessages.DataTooLarge], output.Errors);
        Assert.Equal(7, output.Data!.Refusal!.ExcessBytes);
        _prices.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenAnAgentDevice_WhenItPreviews_ThenItIsRefused()
    {
        // Arrange
        var account = await PaidAsync();

        // Act
        var output = await CreateHandler().HandleAsync(Query(account, "SyncPro", kind: DeviceKind.Agent), Token);

        // Assert
        Assert.Equal([SubscriptionMessages.AgentDeviceCannotChangePlan], output.Errors);
    }

    [UnitFact]
    public async Task GivenPaymentsOff_WhenPreviewed_ThenPaymentsAreDisabled()
    {
        // Arrange
        var account = await PaidAsync();

        // Act
        var output = await CreateHandler(payments: false).HandleAsync(Query(account, "SyncPro"), Token);

        // Assert
        Assert.Equal([SubscriptionMessages.PaymentsDisabled], output.Errors);
    }
}
