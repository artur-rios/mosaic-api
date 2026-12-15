using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Query.Handlers;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Accounts;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Payments;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ArturRios.Mosaic.Query.Tests.Handlers;

public class PreviewPlanChangeQueryHandlerTests
{
    private const string PaddleId = "sub_01hv8x29kz0t586xy6zn1a62ny";

    private static readonly DateTimeOffset s_now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset s_renewal = s_now.AddDays(20);

    private readonly AsyncFakeRepository<Account, long> _accounts = new();
    private readonly AsyncFakeRepository<Subscription, long> _subscriptions = new();
    private readonly Mock<IPaddleClient> _paddle = new();
    private readonly Mock<ITargetRateLimiter> _limiter = new();

    private readonly PaddlePrices _prices = new(
        (from plan in Enum.GetValues<Plan>()
         from period in Enum.GetValues<BillingPeriod>()
         select new PlanChoice(plan, period))
        .ToDictionary(choice => $"pri_{choice.Plan}_{choice.Period}".ToLowerInvariant()));

    public PreviewPlanChangeQueryHandlerTests()
    {
        _limiter.Setup(limiter => limiter.TryAcquire(It.IsAny<string>(), It.IsAny<string>())).Returns(true);
        _limiter.Setup(limiter => limiter.WindowOf(RateLimitScopes.PlanChange)).Returns(TimeSpan.FromHours(1));
        _paddle.Setup(paddle => paddle.PreviewItemsChangeAsync(It.IsAny<PaddleItemsChange>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaddleUpdatePreview(PaddleUpdateOutcome.Updated, new PaddleAmount(467, "USD"),
                new PaddleAmount(1500, "USD"), s_renewal));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private PreviewPlanChangeQueryHandler CreateHandler(bool payments = true) =>
        new(new AccountLimits(payments, null), _prices, _accounts, _subscriptions, _paddle.Object, _limiter.Object,
            new FakeTimeProvider(s_now));

    private async Task<Account> PaidAsync(bool pix = false, long storedBytes = 0)
    {
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-40));
        account.StoredBytes = storedBytes;
        await _accounts.CreateAsync(account, Token);
        await _subscriptions.CreateAsync(new Subscription
        {
            AccountId = account.Id,
            Source = SubscriptionSource.Paddle,
            Plan = Plan.SyncPlus,
            Period = BillingPeriod.Monthly,
            Status = SubscriptionStatus.Active,
            PaysWithPix = pix,
            PaddleSubscriptionId = PaddleId,
            CurrentPeriodEndsAt = s_renewal,
            UpdatedAt = s_now
        }, Token);

        return account;
    }

    private static PreviewPlanChangeQuery Query(Account account, string plan, string period = "Monthly",
        DeviceKind kind = DeviceKind.Full) =>
        new() { AccountId = account.PublicId, DeviceKind = kind, Plan = plan, Period = period };

    [UnitFact]
    public async Task GivenAnUpgrade_WhenPreviewed_ThenItSaysItAppliesNowWithWhatIsChargedNowAndAtEachRenewal()
    {
        // Arrange
        var account = await PaidAsync();

        // Act
        var output = await CreateHandler().HandleAsync(Query(account, "SyncPro"), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([SubscriptionMessages.PlanChangePreviewed], output.Messages);
        Assert.Equal("Now", output.Data!.When);
        Assert.Null(output.Data.EffectiveAt);
        Assert.Equal(new PlanChargeOutput(467, "USD"), output.Data.ChargeNow);
        Assert.Equal(new PlanChargeOutput(1500, "USD", s_renewal), output.Data.Renewal);
        _paddle.Verify(paddle => paddle.PreviewItemsChangeAsync(
            new PaddleItemsChange(PaddleId, "pri_syncpro_monthly", PaddleBilling.ProratedImmediately),
            It.IsAny<CancellationToken>()), Times.Once);
        _paddle.Verify(paddle => paddle.ChangeItemsAsync(It.IsAny<PaddleItemsChange>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [UnitFact]
    public async Task GivenADowngrade_WhenPreviewed_ThenItSaysItAppliesAtTheRenewal()
    {
        // Arrange
        var account = await PaidAsync();
        _paddle.Setup(paddle => paddle.PreviewItemsChangeAsync(It.IsAny<PaddleItemsChange>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaddleUpdatePreview(PaddleUpdateOutcome.Updated, null, new PaddleAmount(299, "USD"), null));

        // Act
        var output = await CreateHandler().HandleAsync(Query(account, "Sync"), Token);

        // Assert
        Assert.Equal("Renewal", output.Data!.When);
        Assert.Equal(s_renewal, output.Data.EffectiveAt);
        Assert.Null(output.Data.ChargeNow);
        Assert.Equal(new PlanChargeOutput(299, "USD", s_renewal), output.Data.Renewal);
        _paddle.Verify(paddle => paddle.PreviewItemsChangeAsync(
            new PaddleItemsChange(PaddleId, "pri_sync_monthly", PaddleBilling.DoNotBill), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [UnitFact]
    public async Task GivenDataOverTheSmallerPlan_WhenPreviewed_ThenItIsRefusedWithHowMuchToDeleteWithoutPaddle()
    {
        // Arrange
        var account = await PaidAsync(storedBytes: 1024L * 1024 * 1024 + 7);

        // Act
        var output = await CreateHandler().HandleAsync(Query(account, "Sync"), Token);

        // Assert
        Assert.Equal([SubscriptionMessages.DataTooLarge], output.Errors);
        Assert.Equal(7, output.Data!.Refusal!.ExcessBytes);
        _paddle.VerifyNoOtherCalls();
        _limiter.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenPaddleUnreachable_WhenPreviewed_ThenItIsUnavailable()
    {
        // Arrange
        var account = await PaidAsync();
        _paddle.Setup(paddle => paddle.PreviewItemsChangeAsync(It.IsAny<PaddleItemsChange>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaddleUpdatePreview(PaddleUpdateOutcome.Unavailable, null, null, null));

        // Act
        var output = await CreateHandler().HandleAsync(Query(account, "SyncPro"), Token);

        // Assert
        Assert.Equal("paddle-unavailable", output.Data!.Refusal!.Code);
    }

    [UnitFact]
    public async Task GivenTheBudgetSpent_WhenPreviewed_ThenItIsRateLimited()
    {
        // Arrange
        var account = await PaidAsync();
        _limiter.Setup(limiter => limiter.TryAcquire(It.IsAny<string>(), It.IsAny<string>())).Returns(false);

        // Act
        var output = await CreateHandler().HandleAsync(Query(account, "SyncPro"), Token);

        // Assert
        Assert.IsAssignableFrom<IRateLimitedOutput>(output);
        _paddle.VerifyNoOtherCalls();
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
