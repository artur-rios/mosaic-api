using ArturRios.Billing;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mosaic.Command.Billing;
using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Accounts;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Handlers;

public class ChangePlanCommandHandlerTests
{
    private const string SubscriptionId = "c4a1d2e3-0000-4000-8000-0000000000b1";

    private static readonly DateTimeOffset s_now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly AsyncFakeRepository<Account, long> _accounts = new();
    private readonly AsyncFakeRepository<Subscription, long> _subscriptions = new();
    private readonly Mock<IBillingProvider> _provider = new();
    private readonly Mock<ILiveConnections> _live = new();
    private readonly Mock<ITargetRateLimiter> _limiter = new();
    private readonly FakeTimeProvider _clock = new(s_now);

    public ChangePlanCommandHandlerTests()
    {
        _limiter.Setup(limiter => limiter.TryAcquire(It.IsAny<string>(), It.IsAny<string>())).Returns(true);
        _limiter.Setup(limiter => limiter.WindowOf(RateLimitScopes.PlanChange)).Returns(TimeSpan.FromHours(1));
        AnswerChange(BillingResult<bool>.Ok(true));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private void AnswerChange(BillingResult<bool> answer) =>
        _provider.Setup(provider => provider.ChangePlanAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<BillingCycles>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(answer);

    private ChangePlanCommandHandler CreateHandler(bool payments = true,
        Data.Relational.Core.Interfaces.IAsyncRepository<Subscription, long>? subscriptions = null) =>
        new(new AccountLimits(payments, null), _accounts, subscriptions ?? _subscriptions, _provider.Object,
            _live.Object, SubscriptionSettings.Default, _limiter.Object, _clock,
            NullLogger<ChangePlanCommandHandler>.Instance);

    private async Task<(Account Account, Subscription Subscription)> PaidAsync(
        BillingPeriod period = BillingPeriod.Monthly, long storedBytes = 0,
        SubscriptionStatus status = SubscriptionStatus.Active)
    {
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-40));
        account.StoredBytes = storedBytes;
        await _accounts.CreateAsync(account, Token);
        var subscription = new Subscription
        {
            AccountId = account.Id,
            Source = SubscriptionSource.Paid,
            Plan = Plan.SyncPlus,
            Period = period,
            Status = status,
            ProviderSubscriptionId = SubscriptionId,
            CurrentPeriodEndsAt = s_now.AddDays(20),
            UpdatedAt = s_now.AddDays(-30)
        };
        await _subscriptions.CreateAsync(subscription, Token);

        return (account, subscription);
    }

    private static ChangePlanCommand Command(Account account, string plan, string period = "Monthly",
        DeviceKind kind = DeviceKind.Full) =>
        new() { AccountId = account.PublicId, DeviceKind = kind, Plan = plan, Period = period };

    private void VerifyChange(string planCode, BillingCycles cycle) =>
        _provider.Verify(provider => provider.ChangePlanAsync(SubscriptionId, planCode, cycle,
            It.Is<string>(key => key.Length > 0), It.IsAny<CancellationToken>()), Times.Once);

    [UnitTheory]
    [InlineData("SyncPro", "Monthly", "syncpro", BillingCycles.Monthly)]
    [InlineData("SyncPlus", "Yearly", "syncplus", BillingCycles.Yearly)]
    [InlineData("Sync", "Yearly", "sync", BillingCycles.Yearly)]
    public async Task GivenAPaidPlan_WhenChangedToOneTheProviderAppliesAtOnce_ThenItIsAskedAndNothingIsStored(
        string plan, string period, string planCode, BillingCycles cycle)
    {
        // Arrange
        var (account, subscription) = await PaidAsync();

        // Act
        var output = await CreateHandler().HandleAsync(Command(account, plan, period), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([SubscriptionMessages.PlanChanging], output.Messages);
        Assert.Equal("Now", output.Data!.When);
        Assert.Null(output.Data.EffectiveAt);
        VerifyChange(planCode, cycle);
        Assert.Equal(Plan.SyncPlus, subscription.Plan);
        Assert.Null(subscription.ScheduledPlan);
        _live.VerifyNoOtherCalls();
        _limiter.Verify(limiter => limiter.TryAcquire(RateLimitScopes.PlanChange, account.PublicId.ToString()), Times.Once);
    }

    [UnitTheory]
    [InlineData(BillingOutcomes.Rejected, "change-refused", SubscriptionMessages.ChangeRefused)]
    [InlineData(BillingOutcomes.Unavailable, "billing-unavailable", SubscriptionMessages.BillingUnavailable)]
    public async Task GivenTheProviderRefusingAChange_WhenAsked_ThenItIsRefusedNamingWhyAndNothingIsStored(
        BillingOutcomes outcome, string code, string message)
    {
        // Arrange
        var (account, subscription) = await PaidAsync();
        AnswerChange(outcome == BillingOutcomes.Rejected
            ? BillingResult<bool>.Rejected("The card was declined.")
            : BillingResult<bool>.Unavailable());

        // Act
        var output = await CreateHandler().HandleAsync(Command(account, "Sync"), Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([message], output.Errors);
        Assert.Equal(code, output.Data!.Refusal!.Code);
        Assert.Null(subscription.ScheduledPlan);
        _live.VerifyNoOtherCalls();
    }

    [UnitTheory]
    [InlineData("Sync", "Monthly", BillingPeriod.Monthly, "sync", BillingCycles.Monthly)]
    [InlineData("SyncPro", "Monthly", BillingPeriod.Yearly, "syncpro", BillingCycles.Monthly)]
    public async Task GivenAChangeTheProviderAppliesAtTheRenewal_WhenAsked_ThenItIsAskedRecordedAndTheDevicesTold(
        string plan, string period, BillingPeriod currentPeriod, string planCode, BillingCycles cycle)
    {
        // Arrange
        var (account, subscription) = await PaidAsync(currentPeriod);

        // Act
        var output = await CreateHandler().HandleAsync(Command(account, plan, period), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([SubscriptionMessages.PlanChangeScheduled], output.Messages);
        Assert.Equal("Renewal", output.Data!.When);
        Assert.Equal(s_now.AddDays(20), output.Data.EffectiveAt);
        VerifyChange(planCode, cycle);
        Assert.Equal(plan, subscription.ScheduledPlan.ToString());
        Assert.Equal(s_now.AddDays(20), subscription.ScheduledAt);
        Assert.Equal(s_now, subscription.UpdatedAt);
        Assert.Equal(plan, output.Data.Subscription!.ScheduledChange!.Plan);
        _live.Verify(live => live.SubscriptionChangedAsync(account.PublicId, It.IsAny<SubscriptionView>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [UnitFact]
    public async Task GivenTheRecordCannotBeSaved_WhenTheProviderScheduledAChange_ThenItIsAnsweredScheduledAndNoOneIsTold()
    {
        // Arrange
        var (account, _) = await PaidAsync();
        var failing = new FailingUpdates<Subscription>(_subscriptions, RelationalErrors.ConcurrencyMessage);

        // Act
        var output = await CreateHandler(subscriptions: failing).HandleAsync(Command(account, "Sync"), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal("Renewal", output.Data!.When);
        Assert.Equal(s_now.AddDays(20), output.Data.EffectiveAt);
        Assert.Null(output.Data.Subscription);
        Assert.Equal(SubscriptionUpdates.SaveAttempts, failing.Updates);
        _live.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenAnotherSaveError_WhenTheProviderScheduledAChange_ThenItIsNotTriedAgain()
    {
        // Arrange
        var (account, _) = await PaidAsync();
        var failing = new FailingUpdates<Subscription>(_subscriptions, "The database is down.");

        // Act
        var output = await CreateHandler(subscriptions: failing).HandleAsync(Command(account, "Sync"), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal(1, failing.Updates);
    }

    [UnitTheory]
    [InlineData(SubscriptionStatus.PastDue, "subscription-past-due")]
    [InlineData(SubscriptionStatus.Unpaid, "subscription-unpaid")]
    [InlineData(SubscriptionStatus.Cancelled, "subscription-cancelled")]
    public async Task GivenASubscriptionThatCannotChange_WhenAChangeIsAsked_ThenItIsRefusedWithoutTheProvider(
        SubscriptionStatus status, string code)
    {
        // Arrange
        var (account, _) = await PaidAsync(status: status);

        // Act
        var output = await CreateHandler().HandleAsync(Command(account, "SyncPro"), Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal(code, output.Data!.Refusal!.Code);
        _provider.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenDataOverTheSmallerPlan_WhenADowngradeIsAsked_ThenItIsRefusedWithoutSpendingTheBudget()
    {
        // Arrange
        var (account, subscription) = await PaidAsync(storedBytes: 2L * 1024 * 1024 * 1024);

        // Act
        var output = await CreateHandler().HandleAsync(Command(account, "Sync"), Token);

        // Assert
        Assert.Equal([SubscriptionMessages.DataTooLarge], output.Errors);
        Assert.Equal(1024L * 1024 * 1024, output.Data!.Refusal!.ExcessBytes);
        Assert.Null(subscription.ScheduledPlan);
        _limiter.VerifyNoOtherCalls();
        _provider.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenTheBudgetSpent_WhenAChangeIsAsked_ThenItIsRateLimited()
    {
        // Arrange
        var (account, _) = await PaidAsync();
        _limiter.Setup(limiter => limiter.TryAcquire(It.IsAny<string>(), It.IsAny<string>())).Returns(false);

        // Act
        var output = await CreateHandler().HandleAsync(Command(account, "SyncPro"), Token);

        // Assert
        Assert.IsAssignableFrom<IRateLimitedOutput>(output);
        Assert.Equal([IdentityMessages.TooManyAttempts], output.Errors);
        _provider.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenAnAgentDevice_WhenItChangesThePlan_ThenItIsRefused()
    {
        // Arrange
        var (account, _) = await PaidAsync();

        // Act
        var output = await CreateHandler().HandleAsync(Command(account, "SyncPro", kind: DeviceKind.Agent), Token);

        // Assert
        Assert.Equal([SubscriptionMessages.AgentDeviceCannotChangePlan], output.Errors);
        _provider.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenPaymentsOff_WhenAChangeIsAsked_ThenPaymentsAreDisabled()
    {
        // Arrange
        var (account, _) = await PaidAsync();

        // Act
        var output = await CreateHandler(payments: false).HandleAsync(Command(account, "SyncPro"), Token);

        // Assert
        Assert.Equal([SubscriptionMessages.PaymentsDisabled], output.Errors);
        _provider.VerifyNoOtherCalls();
    }
}
