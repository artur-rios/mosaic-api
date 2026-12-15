using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Accounts;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Payments;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Handlers;

public class StartCheckoutCommandHandlerTests
{
    private const string SyncPlusYearly = "pri_syncplus_yearly";
    private const string TransactionId = "txn_01hv8wptq8987qeep44cyrewp9";

    private static readonly DateTimeOffset s_now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly Uri s_checkoutUrl = new($"https://mosaic.example/checkout?_ptxn={TransactionId}");

    private readonly AsyncFakeRepository<Account, long> _accounts = new();
    private readonly AsyncFakeRepository<Subscription, long> _subscriptions = new();
    private readonly Mock<IPaddleClient> _paddle = new();
    private readonly Mock<ITargetRateLimiter> _limiter = new();
    private readonly FakeTimeProvider _clock = new(s_now);

    private readonly PaddlePrices _prices = new(new Dictionary<string, PlanChoice>
    {
        ["pri_sync_monthly"] = new(Plan.Sync, BillingPeriod.Monthly),
        [SyncPlusYearly] = new(Plan.SyncPlus, BillingPeriod.Yearly)
    });

    public StartCheckoutCommandHandlerTests()
    {
        _limiter.Setup(limiter => limiter.TryAcquire(It.IsAny<string>(), It.IsAny<string>())).Returns(true);
        _limiter.Setup(limiter => limiter.WindowOf(RateLimitScopes.Checkout)).Returns(TimeSpan.FromHours(1));
        _paddle.Setup(paddle => paddle.CreateCheckoutAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaddleCheckout(TransactionId, s_checkoutUrl));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private StartCheckoutCommandHandler CreateHandler(bool payments = true) =>
        new(new AccountLimits(payments, null), payments ? _prices : PaddlePrices.None, _accounts, _subscriptions,
            _paddle.Object, _limiter.Object, _clock, NullLogger<StartCheckoutCommandHandler>.Instance);

    private async Task<Account> AccountAsync()
    {
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-10));
        await _accounts.CreateAsync(account, Token);

        return account;
    }

    private async Task SubscriptionAsync(Account account, SubscriptionSource source, SubscriptionStatus status,
        DateTimeOffset? periodEndsAt)
    {
        await _subscriptions.CreateAsync(new Subscription
        {
            AccountId = account.Id,
            Source = source,
            Plan = Plan.Sync,
            Period = source == SubscriptionSource.Paddle ? BillingPeriod.Monthly : null,
            Status = status,
            CurrentPeriodEndsAt = periodEndsAt,
            UpdatedAt = s_now
        }, Token);
    }

    private static StartCheckoutCommand Command(Account account, string? plan = "SyncPlus", string? period = "Yearly",
        DeviceKind kind = DeviceKind.Full) =>
        new() { AccountId = account.PublicId, DeviceKind = kind, Plan = plan, Period = period };

    private void PaddleNotAsked() =>
        _paddle.Verify(paddle => paddle.CreateCheckoutAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);

    [UnitFact]
    public async Task GivenAnAccountWithoutASubscription_WhenACheckoutIsStarted_ThenPaddleIsAskedForThePlansPriceWithOnlyThePublicId()
    {
        // Arrange
        var account = await AccountAsync();

        // Act
        var output = await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([SubscriptionMessages.CheckoutStarted], output.Messages);
        Assert.Equal(TransactionId, output.Data!.TransactionId);
        Assert.Equal(s_checkoutUrl.AbsoluteUri, output.Data.CheckoutUrl);
        _paddle.Verify(paddle => paddle.CreateCheckoutAsync(SyncPlusYearly, account.PublicId, It.IsAny<CancellationToken>()),
            Times.Once);
        _limiter.Verify(limiter => limiter.TryAcquire(RateLimitScopes.Checkout, account.PublicId.ToString()), Times.Once);
        Assert.Empty(_subscriptions.Query());
    }

    [UnitTheory]
    [InlineData(SubscriptionStatus.Ended, null)]
    [InlineData(SubscriptionStatus.Cancelled, -1)]
    public async Task GivenASubscriptionThatIsNoLongerLive_WhenACheckoutIsStarted_ThenItStarts(SubscriptionStatus status,
        int? daysLeft)
    {
        // Arrange
        var account = await AccountAsync();
        await SubscriptionAsync(account, SubscriptionSource.Paddle, status,
            daysLeft is { } days ? s_now.AddDays(days) : null);

        // Act
        var output = await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
    }

    [UnitTheory]
    [InlineData(SubscriptionSource.Paddle, SubscriptionStatus.Active, 10)]
    [InlineData(SubscriptionSource.Paddle, SubscriptionStatus.PastDue, 10)]
    [InlineData(SubscriptionSource.Paddle, SubscriptionStatus.Cancelled, 10)]
    [InlineData(SubscriptionSource.Grant, SubscriptionStatus.Active, null)]
    public async Task GivenALiveSubscriptionOrGrant_WhenACheckoutIsStarted_ThenItIsRefusedAndPaddleIsNotAsked(
        SubscriptionSource source, SubscriptionStatus status, int? daysLeft)
    {
        // Arrange
        var account = await AccountAsync();
        await SubscriptionAsync(account, source, status, daysLeft is { } days ? s_now.AddDays(days) : null);

        // Act
        var output = await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([SubscriptionMessages.SubscriptionLive], output.Errors);
        PaddleNotAsked();
    }

    [UnitFact]
    public async Task GivenPaymentsOff_WhenACheckoutIsStarted_ThenThereIsNothingToSell()
    {
        // Arrange
        var account = await AccountAsync();

        // Act
        var output = await CreateHandler(payments: false).HandleAsync(Command(account), Token);

        // Assert
        Assert.Equal([SubscriptionMessages.PaymentsDisabled], output.Errors);
        PaddleNotAsked();
    }

    [UnitFact]
    public async Task GivenAnAgentDevice_WhenACheckoutIsStarted_ThenItIsRefused()
    {
        // Arrange
        var account = await AccountAsync();

        // Act
        var output = await CreateHandler().HandleAsync(Command(account, kind: DeviceKind.Agent), Token);

        // Assert
        Assert.Equal([SubscriptionMessages.AgentDeviceCannotSubscribe], output.Errors);
        PaddleNotAsked();
    }

    [UnitTheory]
    [InlineData(null, "Yearly")]
    [InlineData("SyncPlus", null)]
    [InlineData("syncplus", "Yearly")]
    [InlineData("SyncPlus", "Weekly")]
    [InlineData("1", "Yearly")]
    [InlineData("SyncPro", "Monthly")]
    public async Task GivenAPlanOrPeriodNotSold_WhenACheckoutIsStarted_ThenItIsRefused(string? plan, string? period)
    {
        // Arrange
        var account = await AccountAsync();

        // Act
        var output = await CreateHandler().HandleAsync(Command(account, plan, period), Token);

        // Assert
        Assert.Equal([SubscriptionMessages.PlanInvalid], output.Errors);
        PaddleNotAsked();
    }

    [UnitFact]
    public async Task GivenAnAccountThatNoLongerExists_WhenACheckoutIsStarted_ThenItIsNotFound()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_now);

        // Act
        var output = await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.Equal([AccountMessages.AccountNotFound], output.Errors);
        PaddleNotAsked();
    }

    [UnitFact]
    public async Task GivenTheAccountSpentItsBudget_WhenACheckoutIsStarted_ThenItIsRefusedForAWhile()
    {
        // Arrange
        var account = await AccountAsync();
        _limiter.Setup(limiter => limiter.TryAcquire(RateLimitScopes.Checkout, It.IsAny<string>())).Returns(false);

        // Act
        var output = await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.Equal([IdentityMessages.TooManyAttempts], output.Errors);
        Assert.Equal(TimeSpan.FromHours(1), Assert.IsType<IRateLimitedOutput>(output, exactMatch: false).RetryAfter);
        PaddleNotAsked();
    }

    [UnitFact]
    public async Task GivenPaddleUnavailable_WhenACheckoutIsStarted_ThenItSaysSo()
    {
        // Arrange
        var account = await AccountAsync();
        _paddle.Setup(paddle => paddle.CreateCheckoutAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((PaddleCheckout?)null);

        // Act
        var output = await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.Equal([SubscriptionMessages.CheckoutUnavailable], output.Errors);
    }
}
