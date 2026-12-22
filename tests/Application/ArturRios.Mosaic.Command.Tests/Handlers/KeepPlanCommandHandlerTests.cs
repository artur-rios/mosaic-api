using ArturRios.Billing;
using ArturRios.Data.Relational.Core.Repositories;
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

public class KeepPlanCommandHandlerTests
{
    private const string SubscriptionId = "c4a1d2e3-0000-4000-8000-0000000000b1";

    private static readonly DateTimeOffset s_now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly AsyncFakeRepository<Account, long> _accounts = new();
    private readonly AsyncFakeRepository<Subscription, long> _subscriptions = new();
    private readonly Mock<IBillingProvider> _provider = new();
    private readonly Mock<ILiveConnections> _live = new();
    private readonly Mock<ITargetRateLimiter> _limiter = new();
    private readonly FakeTimeProvider _clock = new(s_now);

    public KeepPlanCommandHandlerTests()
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

    private KeepPlanCommandHandler CreateHandler(bool payments = true,
        Data.Relational.Core.Interfaces.IAsyncRepository<Subscription, long>? subscriptions = null) =>
        new(new AccountLimits(payments, null), _accounts, subscriptions ?? _subscriptions, _provider.Object,
            _live.Object, SubscriptionSettings.Default, _limiter.Object, _clock,
            NullLogger<KeepPlanCommandHandler>.Instance);

    private async Task<(Account Account, Subscription? Subscription)> AccountAsync(bool scheduled = true,
        bool subscribed = true)
    {
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-40));
        await _accounts.CreateAsync(account, Token);

        if (!subscribed)
        {
            return (account, null);
        }

        var subscription = new Subscription
        {
            AccountId = account.Id,
            Source = SubscriptionSource.Paid,
            Plan = Plan.SyncPlus,
            Period = BillingPeriod.Yearly,
            Status = SubscriptionStatus.Active,
            ProviderSubscriptionId = SubscriptionId,
            CurrentPeriodEndsAt = s_now.AddDays(20),
            UpdatedAt = s_now.AddDays(-30)
        };

        if (scheduled)
        {
            subscription.Schedule(new PlanChoice(Plan.Sync, BillingPeriod.Monthly), s_now.AddDays(20));
        }

        await _subscriptions.CreateAsync(subscription, Token);

        return (account, subscription);
    }

    private static KeepPlanCommand Command(Account account, DeviceKind kind = DeviceKind.Full) =>
        new() { AccountId = account.PublicId, DeviceKind = kind };

    [UnitFact]
    public async Task GivenAScheduledChange_WhenThePlanIsKept_ThenTheProviderKeepsTheCurrentPlanAndTheRecordIsCleared()
    {
        // Arrange
        var (account, subscription) = await AccountAsync();

        // Act
        var output = await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([SubscriptionMessages.PlanKept], output.Messages);
        _provider.Verify(provider => provider.ChangePlanAsync(SubscriptionId, "syncplus", BillingCycles.Yearly,
            It.Is<string>(key => key.Length > 0), It.IsAny<CancellationToken>()), Times.Once);
        Assert.Null(subscription!.ScheduledChoice);
        Assert.Null(subscription.ScheduledAt);
        Assert.Equal(s_now, subscription.UpdatedAt);
        Assert.Null(output.Data!.Subscription!.ScheduledChange);
        _live.Verify(live => live.SubscriptionChangedAsync(account.PublicId, It.IsAny<SubscriptionView>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [UnitTheory]
    [InlineData(BillingOutcomes.Rejected, "change-refused")]
    [InlineData(BillingOutcomes.Unavailable, "billing-unavailable")]
    public async Task GivenTheProviderNotKeepingThePlan_WhenThePlanIsKept_ThenTheChangeStaysScheduled(
        BillingOutcomes outcome, string code)
    {
        // Arrange
        var (account, subscription) = await AccountAsync();
        AnswerChange(outcome == BillingOutcomes.Rejected
            ? BillingResult<bool>.Rejected("A change is already waiting.")
            : BillingResult<bool>.Unavailable());

        // Act
        var output = await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal(code, output.Data!.Refusal!.Code);
        Assert.Equal(Plan.Sync, subscription!.ScheduledPlan);
        _live.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenTheRecordCannotBeCleared_WhenTheProviderKeptThePlan_ThenThePlanIsAnsweredKept()
    {
        // Arrange
        var (account, _) = await AccountAsync();
        var failing = new FailingUpdates<Subscription>(_subscriptions, RelationalErrors.ConcurrencyMessage);

        // Act
        var output = await CreateHandler(subscriptions: failing).HandleAsync(Command(account), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([SubscriptionMessages.PlanKept], output.Messages);
        Assert.Equal(3, failing.Updates);
        _live.VerifyNoOtherCalls();
    }

    [UnitTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenNothingScheduled_WhenThePlanIsKept_ThenTheAnswerIsTheSameAndNothingIsAsked(bool subscribed)
    {
        // Arrange
        var (account, _) = await AccountAsync(scheduled: false, subscribed: subscribed);

        // Act
        var output = await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([SubscriptionMessages.PlanKept], output.Messages);
        Assert.Equal(subscribed, output.Data!.Subscription is not null);
        _provider.VerifyNoOtherCalls();
        _limiter.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenTheBudgetSpent_WhenAScheduledChangeIsKept_ThenItIsRateLimited()
    {
        // Arrange
        var (account, subscription) = await AccountAsync();
        _limiter.Setup(limiter => limiter.TryAcquire(It.IsAny<string>(), It.IsAny<string>())).Returns(false);

        // Act
        var output = await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.IsAssignableFrom<IRateLimitedOutput>(output);
        Assert.Equal(Plan.Sync, subscription!.ScheduledPlan);
        _provider.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenAnAgentDevice_WhenItKeepsThePlan_ThenItIsRefused()
    {
        // Arrange
        var (account, _) = await AccountAsync();

        // Act
        var output = await CreateHandler().HandleAsync(Command(account, DeviceKind.Agent), Token);

        // Assert
        Assert.Equal([SubscriptionMessages.AgentDeviceCannotChangePlan], output.Errors);
        _provider.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenPaymentsOff_WhenThePlanIsKept_ThenPaymentsAreDisabled()
    {
        // Arrange
        var (account, _) = await AccountAsync();

        // Act
        var output = await CreateHandler(payments: false).HandleAsync(Command(account), Token);

        // Assert
        Assert.Equal([SubscriptionMessages.PaymentsDisabled], output.Errors);
    }
}
