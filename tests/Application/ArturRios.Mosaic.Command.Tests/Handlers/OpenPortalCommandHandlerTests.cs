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
using ArturRios.Util.Test.Logging;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Handlers;

public class OpenPortalCommandHandlerTests
{
    private const string CustomerId = "ctm_01hv6y1jedq4p1n0yqn5ba3ky4";
    private const string SubscriptionId = "sub_01hv8x29kz0t586xy6zn1a62ny";
    private const string Portal = "https://sandbox-customer-portal.paddle.com/cpl_01j7zbyqs3vah3aafp4jf62qaw";

    private static readonly DateTimeOffset s_now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private static readonly PaddlePortalSession s_session = new(new Uri($"{Portal}?action=overview&token=pga_x"),
        new Uri($"{Portal}?action=cancel_subscription&subscription_id={SubscriptionId}&token=pga_x"),
        new Uri($"{Portal}?action=update_subscription_payment_method&subscription_id={SubscriptionId}&token=pga_x"));

    private readonly AsyncFakeRepository<Account, long> _accounts = new();
    private readonly AsyncFakeRepository<Subscription, long> _subscriptions = new();
    private readonly Mock<IPaddleClient> _paddle = new();
    private readonly Mock<ITargetRateLimiter> _limiter = new();
    private readonly FakeTimeProvider _clock = new(s_now);
    private readonly RecordingLoggerProvider _logs = new();

    public OpenPortalCommandHandlerTests()
    {
        _limiter.Setup(limiter => limiter.TryAcquire(It.IsAny<string>(), It.IsAny<string>())).Returns(true);
        _limiter.Setup(limiter => limiter.WindowOf(RateLimitScopes.Portal)).Returns(TimeSpan.FromHours(1));
        _paddle.Setup(paddle => paddle.CreatePortalSessionAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(s_session);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private OpenPortalCommandHandler CreateHandler(bool payments = true) =>
        new(new AccountLimits(payments, null), _accounts, _subscriptions, _paddle.Object, _limiter.Object, _clock,
            new LoggerFactory([_logs]).CreateLogger<OpenPortalCommandHandler>());

    private async Task<Account> AccountAsync()
    {
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-10));
        await _accounts.CreateAsync(account, Token);

        return account;
    }

    private async Task SubscriptionAsync(Account account, SubscriptionStatus status = SubscriptionStatus.Active,
        int periodDaysLeft = 20, SubscriptionSource source = SubscriptionSource.Paddle,
        string? customerId = CustomerId, string? subscriptionId = SubscriptionId)
    {
        await _subscriptions.CreateAsync(new Subscription
        {
            AccountId = account.Id,
            Source = source,
            Plan = Plan.SyncPlus,
            Period = source == SubscriptionSource.Paddle ? BillingPeriod.Monthly : null,
            Status = status,
            PaddleCustomerId = source == SubscriptionSource.Paddle ? customerId : null,
            PaddleSubscriptionId = source == SubscriptionSource.Paddle ? subscriptionId : null,
            CurrentPeriodEndsAt = s_now.AddDays(periodDaysLeft),
            UpdatedAt = s_now
        }, Token);
    }

    private static OpenPortalCommand Command(Account account, DeviceKind kind = DeviceKind.Full) =>
        new() { AccountId = account.PublicId, DeviceKind = kind };

    private void PaddleNotAsked() =>
        _paddle.Verify(paddle => paddle.CreatePortalSessionAsync(It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Never);

    private void NoLinkWasLogged() =>
        Assert.All(_logs.Entries, entry => Assert.DoesNotContain("pga_", entry.Message, StringComparison.Ordinal));

    [UnitTheory]
    [InlineData(SubscriptionStatus.Active, 20)]
    [InlineData(SubscriptionStatus.PastDue, -2)]
    [InlineData(SubscriptionStatus.Cancelled, 3)]
    public async Task GivenAPaidSubscriptionThatIsLive_WhenThePortalIsOpened_ThenPaddleIsAskedWithItsIdsAloneAndItsLinksAreAnswered(
        SubscriptionStatus status, int periodDaysLeft)
    {
        // Arrange
        var account = await AccountAsync();
        await SubscriptionAsync(account, status, periodDaysLeft);

        // Act
        var output = await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([SubscriptionMessages.PortalOpened], output.Messages);
        Assert.Equal(s_session.Overview.AbsoluteUri, output.Data!.Overview);
        Assert.Equal(s_session.Cancel!.AbsoluteUri, output.Data.Cancel);
        Assert.Equal(s_session.UpdatePaymentMethod!.AbsoluteUri, output.Data.UpdatePaymentMethod);
        _paddle.Verify(paddle => paddle.CreatePortalSessionAsync(CustomerId, SubscriptionId, It.IsAny<CancellationToken>()),
            Times.Once);
        _limiter.Verify(limiter => limiter.TryAcquire(RateLimitScopes.Portal, account.PublicId.ToString()), Times.Once);
        NoLinkWasLogged();
    }

    [UnitFact]
    public async Task GivenPaddleAnsweredOnlyTheOverview_WhenThePortalIsOpened_ThenTheOtherLinksAreNull()
    {
        // Arrange
        var account = await AccountAsync();
        await SubscriptionAsync(account);
        _paddle.Setup(paddle => paddle.CreatePortalSessionAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaddlePortalSession(s_session.Overview, null, null));

        // Act
        var output = await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.True(output.Success);
        Assert.Equal(s_session.Overview.AbsoluteUri, output.Data!.Overview);
        Assert.Null(output.Data.Cancel);
        Assert.Null(output.Data.UpdatePaymentMethod);
    }

    [UnitFact]
    public async Task GivenPaymentsOff_WhenThePortalIsOpened_ThenItIsRefusedAsDisabled()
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
    public async Task GivenAnAgentDevice_WhenThePortalIsOpened_ThenItIsRefused()
    {
        // Arrange
        var account = await AccountAsync();
        await SubscriptionAsync(account);

        // Act
        var output = await CreateHandler().HandleAsync(Command(account, DeviceKind.Agent), Token);

        // Assert
        Assert.Equal([SubscriptionMessages.AgentDeviceCannotManageBilling], output.Errors);
        PaddleNotAsked();
    }

    [UnitFact]
    public async Task GivenNoAccount_WhenThePortalIsOpened_ThenItIsNotFound()
    {
        // Act
        var output = await CreateHandler().HandleAsync(new OpenPortalCommand { AccountId = Guid.NewGuid() }, Token);

        // Assert
        Assert.Equal([AccountMessages.AccountNotFound], output.Errors);
        PaddleNotAsked();
    }

    [UnitFact]
    public async Task GivenNoSubscription_WhenThePortalIsOpened_ThenThereIsNothingToManage()
    {
        // Arrange
        var account = await AccountAsync();

        // Act
        var output = await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.Equal([SubscriptionMessages.NoPaidSubscriptionToManage], output.Errors);
        PaddleNotAsked();
        _limiter.Verify(limiter => limiter.TryAcquire(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [UnitTheory]
    [InlineData(SubscriptionSource.Grant, SubscriptionStatus.Active, 20, CustomerId, SubscriptionId)]
    [InlineData(SubscriptionSource.Paddle, SubscriptionStatus.Ended, -5, CustomerId, SubscriptionId)]
    [InlineData(SubscriptionSource.Paddle, SubscriptionStatus.Cancelled, -1, CustomerId, SubscriptionId)]
    [InlineData(SubscriptionSource.Paddle, SubscriptionStatus.Active, 20, null, SubscriptionId)]
    [InlineData(SubscriptionSource.Paddle, SubscriptionStatus.Active, 20, CustomerId, null)]
    public async Task GivenNoPaidSubscriptionToManage_WhenThePortalIsOpened_ThenItIsRefused(SubscriptionSource source,
        SubscriptionStatus status, int periodDaysLeft, string? customerId, string? subscriptionId)
    {
        // Arrange
        var account = await AccountAsync();
        await SubscriptionAsync(account, status, periodDaysLeft, source, customerId, subscriptionId);

        // Act
        var output = await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.Equal([SubscriptionMessages.NoPaidSubscriptionToManage], output.Errors);
        PaddleNotAsked();
    }

    [UnitFact]
    public async Task GivenTheAccountSpentItsBudget_WhenThePortalIsOpened_ThenItIsRefusedForItsRate()
    {
        // Arrange
        var account = await AccountAsync();
        await SubscriptionAsync(account);
        _limiter.Setup(limiter => limiter.TryAcquire(RateLimitScopes.Portal, It.IsAny<string>())).Returns(false);

        // Act
        var output = await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.Equal([IdentityMessages.TooManyAttempts], output.Errors);
        Assert.Equal(TimeSpan.FromHours(1), Assert.IsType<IRateLimitedOutput>(output, exactMatch: false).RetryAfter);
        PaddleNotAsked();
    }

    [UnitFact]
    public async Task GivenPaddleCannotOpenASession_WhenThePortalIsOpened_ThenItIsUnavailable()
    {
        // Arrange
        var account = await AccountAsync();
        await SubscriptionAsync(account);
        _paddle.Setup(paddle => paddle.CreatePortalSessionAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((PaddlePortalSession?)null);

        // Act
        var output = await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.Equal([SubscriptionMessages.PortalUnavailable], output.Errors);
    }
}
