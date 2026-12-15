using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Accounts;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Payments;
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
    private const string PaddleId = "sub_01hv8x29kz0t586xy6zn1a62ny";

    private static readonly DateTimeOffset s_now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly AsyncFakeRepository<Account, long> _accounts = new();
    private readonly AsyncFakeRepository<Subscription, long> _subscriptions = new();
    private readonly Mock<IPaddleClient> _paddle = new();
    private readonly Mock<IScheduledChangeNotice> _notice = new();
    private readonly Mock<ILiveConnections> _live = new();
    private readonly Mock<ITargetRateLimiter> _limiter = new();
    private readonly FakeTimeProvider _clock = new(s_now);

    private readonly PaddlePrices _prices = new(
        (from plan in Enum.GetValues<Plan>()
         from period in Enum.GetValues<BillingPeriod>()
         select new PlanChoice(plan, period))
        .ToDictionary(choice => $"pri_{choice.Plan}_{choice.Period}".ToLowerInvariant()));

    public ChangePlanCommandHandlerTests()
    {
        _limiter.Setup(limiter => limiter.TryAcquire(It.IsAny<string>(), It.IsAny<string>())).Returns(true);
        _limiter.Setup(limiter => limiter.WindowOf(RateLimitScopes.PlanChange)).Returns(TimeSpan.FromHours(1));
        _paddle.Setup(paddle => paddle.ChangeItemsAsync(It.IsAny<PaddleItemsChange>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaddleUpdate(PaddleUpdateOutcome.Updated, s_now));
        _notice.Setup(notice => notice.SendAsync(It.IsAny<Subscription>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaddleUpdate(PaddleUpdateOutcome.Updated, s_now));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ChangePlanCommandHandler CreateHandler(bool payments = true,
        Data.Relational.Core.Interfaces.IAsyncRepository<Subscription, long>? subscriptions = null) =>
        new(new AccountLimits(payments, null), _prices, _accounts, subscriptions ?? _subscriptions, _paddle.Object,
            _notice.Object, _live.Object, SubscriptionSettings.Default, _limiter.Object, _clock,
            NullLogger<ChangePlanCommandHandler>.Instance);

    private async Task<(Account Account, Subscription Subscription)> PaidAsync(int daysToRenewal = 20,
        bool pix = false, long storedBytes = 0)
    {
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-40));
        account.StoredBytes = storedBytes;
        await _accounts.CreateAsync(account, Token);
        var subscription = new Subscription
        {
            AccountId = account.Id,
            Source = SubscriptionSource.Paddle,
            Plan = Plan.SyncPlus,
            Period = BillingPeriod.Monthly,
            Status = SubscriptionStatus.Active,
            PaysWithPix = pix,
            PaddleSubscriptionId = PaddleId,
            CurrentPeriodEndsAt = s_now.AddDays(daysToRenewal),
            UpdatedAt = s_now.AddDays(-30)
        };
        await _subscriptions.CreateAsync(subscription, Token);

        return (account, subscription);
    }

    private static ChangePlanCommand Command(Account account, string plan, string period = "Monthly",
        DeviceKind kind = DeviceKind.Full) =>
        new() { AccountId = account.PublicId, DeviceKind = kind, Plan = plan, Period = period };

    [UnitFact]
    public async Task GivenACardPaidPlan_WhenUpgraded_ThenPaddleIsAskedAtOnceAndNothingIsStored()
    {
        // Arrange
        var (account, subscription) = await PaidAsync();

        // Act
        var output = await CreateHandler().HandleAsync(Command(account, "SyncPro"), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([SubscriptionMessages.PlanChanging], output.Messages);
        Assert.Equal("Now", output.Data!.When);
        _paddle.Verify(paddle => paddle.ChangeItemsAsync(
            new PaddleItemsChange(PaddleId, "pri_syncpro_monthly", PaddleBilling.ProratedImmediately),
            It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(Plan.SyncPlus, subscription.Plan);
        Assert.Null(subscription.ScheduledPlan);
        _limiter.Verify(limiter => limiter.TryAcquire(RateLimitScopes.PlanChange, account.PublicId.ToString()), Times.Once);
    }

    [UnitTheory]
    [InlineData(PaddleUpdateOutcome.PaymentDeclined, "payment-declined")]
    [InlineData(PaddleUpdateOutcome.PastDue, "subscription-past-due")]
    [InlineData(PaddleUpdateOutcome.Cancelled, "subscription-cancelled")]
    [InlineData(PaddleUpdateOutcome.RenewalLocked, "renewal-in-progress")]
    [InlineData(PaddleUpdateOutcome.Unavailable, "paddle-unavailable")]
    [InlineData(PaddleUpdateOutcome.Refused, "paddle-unavailable")]
    public async Task GivenPaddleRefusingAnUpgrade_WhenAsked_ThenItIsRefusedNamingWhy(PaddleUpdateOutcome outcome,
        string code)
    {
        // Arrange
        var (account, _) = await PaidAsync();
        _paddle.Setup(paddle => paddle.ChangeItemsAsync(It.IsAny<PaddleItemsChange>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaddleUpdate(outcome, null));

        // Act
        var output = await CreateHandler().HandleAsync(Command(account, "SyncPro"), Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal(code, output.Data!.Refusal!.Code);
    }

    [UnitFact]
    public async Task GivenADowngradeFarFromTheRenewal_WhenAsked_ThenItIsScheduledAndTheDevicesToldWithoutPaddle()
    {
        // Arrange
        var (account, subscription) = await PaidAsync();

        // Act
        var output = await CreateHandler().HandleAsync(Command(account, "Sync"), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([SubscriptionMessages.PlanChangeScheduled], output.Messages);
        Assert.Equal("Renewal", output.Data!.When);
        Assert.Equal(s_now.AddDays(20), output.Data.EffectiveAt);
        Assert.Equal(Plan.Sync, subscription.ScheduledPlan);
        Assert.Equal(s_now.AddDays(20), subscription.ScheduledAt);
        Assert.Null(subscription.ScheduledSentAt);
        Assert.Equal("Sync", output.Data.Subscription!.ScheduledChange!.Plan);
        _paddle.VerifyNoOtherCalls();
        _notice.VerifyNoOtherCalls();
        _live.Verify(live => live.SubscriptionChangedAsync(account.PublicId, It.IsAny<SubscriptionView>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [UnitFact]
    public async Task GivenAPixPaidPlan_WhenUpgraded_ThenItIsScheduledForTheRenewal()
    {
        // Arrange
        var (account, subscription) = await PaidAsync(pix: true);

        // Act
        var output = await CreateHandler().HandleAsync(Command(account, "SyncPro", "Yearly"), Token);

        // Assert
        Assert.Equal("Renewal", output.Data!.When);
        Assert.Equal(new PlanChoice(Plan.SyncPro, BillingPeriod.Yearly), subscription.ScheduledChoice);
        _paddle.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenARenewalWithinThreeDays_WhenADowngradeIsScheduled_ThenPaddleIsToldAtOnce()
    {
        // Arrange
        var (account, subscription) = await PaidAsync(daysToRenewal: 2);

        // Act
        var output = await CreateHandler().HandleAsync(Command(account, "Sync"), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        _notice.Verify(notice => notice.SendAsync(subscription, It.IsAny<CancellationToken>()), Times.Once);
    }

    [UnitFact]
    public async Task GivenPaddleRenewingNow_WhenADowngradeIsScheduled_ThenItIsNotScheduled()
    {
        // Arrange
        var (account, subscription) = await PaidAsync(daysToRenewal: 0);
        subscription.CurrentPeriodEndsAt = s_now.AddMinutes(10);
        _notice.Setup(notice => notice.SendAsync(It.IsAny<Subscription>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaddleUpdate(PaddleUpdateOutcome.RenewalLocked, null));

        // Act
        var output = await CreateHandler().HandleAsync(Command(account, "Sync"), Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal("renewal-in-progress", output.Data!.Refusal!.Code);
        Assert.Null(subscription.ScheduledPlan);
        _live.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenPaddleUnreachableNearTheRenewal_WhenADowngradeIsScheduled_ThenItStaysScheduled()
    {
        // Arrange
        var (account, subscription) = await PaidAsync(daysToRenewal: 1);
        _notice.Setup(notice => notice.SendAsync(It.IsAny<Subscription>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaddleUpdate(PaddleUpdateOutcome.Unavailable, null));

        // Act
        var output = await CreateHandler().HandleAsync(Command(account, "Sync"), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal(Plan.Sync, subscription.ScheduledPlan);
    }

    [UnitFact]
    public async Task GivenTheScheduleCannotBeSaved_WhenADowngradeIsAsked_ThenItIsRefusedAndNoOneIsTold()
    {
        // Arrange
        var (account, _) = await PaidAsync();

        // Act
        var output = await CreateHandler(subscriptions: new FailingUpdates<Subscription>(_subscriptions, "conflict"))
            .HandleAsync(Command(account, "Sync"), Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal("plan-change-unavailable", output.Data!.Refusal!.Code);
        _live.VerifyNoOtherCalls();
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
        _paddle.VerifyNoOtherCalls();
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
    }
}
