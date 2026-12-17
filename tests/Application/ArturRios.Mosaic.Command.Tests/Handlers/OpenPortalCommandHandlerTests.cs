using ArturRios.Billing;
using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Accounts;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Logging;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.Logging;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Handlers;

public class OpenPortalCommandHandlerTests
{
    private const string CustomerId = "c4a1d2e3-0000-4000-8000-0000000000a1";
    private const string SubscriptionId = "c4a1d2e3-0000-4000-8000-0000000000b1";

    private static readonly DateTimeOffset s_now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private static readonly Uri s_session = new("https://moneta.example/customer/session?token=sl_secret");

    private readonly AsyncFakeRepository<Account, long> _accounts = new();
    private readonly AsyncFakeRepository<Subscription, long> _subscriptions = new();
    private readonly Mock<IBillingProvider> _provider = new();
    private readonly Mock<ITargetRateLimiter> _limiter = new();
    private readonly RecordingLoggerProvider _logs = new();

    public OpenPortalCommandHandlerTests()
    {
        _limiter.Setup(limiter => limiter.TryAcquire(It.IsAny<string>(), It.IsAny<string>())).Returns(true);
        _limiter.Setup(limiter => limiter.WindowOf(RateLimitScopes.Portal)).Returns(TimeSpan.FromHours(1));
        AnswerSession(BillingResult<Uri>.Ok(s_session));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private void AnswerSession(BillingResult<Uri> answer) =>
        _provider.Setup(provider => provider.CreatePortalSessionAsync(It.IsAny<string>(), It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(answer);

    private OpenPortalCommandHandler CreateHandler(bool payments = true) =>
        new(new AccountLimits(payments, null), _accounts, _subscriptions, _provider.Object, _limiter.Object,
            new LoggerFactory([_logs]).CreateLogger<OpenPortalCommandHandler>());

    private async Task<Account> AccountAsync()
    {
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-10));
        await _accounts.CreateAsync(account, Token);

        return account;
    }

    private async Task SubscriptionAsync(Account account, SubscriptionStatus status = SubscriptionStatus.Active,
        int periodDaysLeft = 20, SubscriptionSource source = SubscriptionSource.Paid,
        string? customerId = CustomerId, string? subscriptionId = SubscriptionId)
    {
        await _subscriptions.CreateAsync(new Subscription
        {
            AccountId = account.Id,
            Source = source,
            Plan = Plan.SyncPlus,
            Period = source == SubscriptionSource.Paid ? BillingPeriod.Monthly : null,
            Status = status,
            ProviderCustomerId = source == SubscriptionSource.Paid ? customerId : null,
            ProviderSubscriptionId = source == SubscriptionSource.Paid ? subscriptionId : null,
            CurrentPeriodEndsAt = s_now.AddDays(periodDaysLeft),
            UpdatedAt = s_now
        }, Token);
    }

    private static OpenPortalCommand Command(Account account, DeviceKind kind = DeviceKind.Full) =>
        new() { AccountId = account.PublicId, DeviceKind = kind };

    private void ProviderNotAsked() => _provider.VerifyNoOtherCalls();

    private void NoLinkWasLogged() =>
        Assert.All(_logs.Entries, entry => Assert.DoesNotContain("sl_secret", entry.Message, StringComparison.Ordinal));

    [UnitTheory]
    [InlineData(SubscriptionStatus.Active, 20)]
    [InlineData(SubscriptionStatus.PastDue, -2)]
    [InlineData(SubscriptionStatus.Cancelled, 3)]
    [InlineData(SubscriptionStatus.Cancelled, -1)]
    [InlineData(SubscriptionStatus.Unpaid, -2)]
    public async Task GivenAPaidSubscriptionThatIsNotEnded_WhenThePortalIsOpened_ThenTheProviderIsAskedWithItsIdsAndItsLinkIsAnswered(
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
        Assert.Equal(s_session.AbsoluteUri, output.Data!.Url);
        _provider.Verify(provider => provider.CreatePortalSessionAsync(CustomerId, SubscriptionId,
            It.IsAny<CancellationToken>()), Times.Once);
        _limiter.Verify(limiter => limiter.TryAcquire(RateLimitScopes.Portal, account.PublicId.ToString()), Times.Once);
        NoLinkWasLogged();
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
        ProviderNotAsked();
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
        ProviderNotAsked();
    }

    [UnitFact]
    public async Task GivenNoAccount_WhenThePortalIsOpened_ThenItIsNotFound()
    {
        // Act
        var output = await CreateHandler().HandleAsync(new OpenPortalCommand { AccountId = Guid.NewGuid() }, Token);

        // Assert
        Assert.Equal([AccountMessages.AccountNotFound], output.Errors);
        ProviderNotAsked();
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
        ProviderNotAsked();
        _limiter.Verify(limiter => limiter.TryAcquire(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [UnitTheory]
    [InlineData(SubscriptionSource.Grant, SubscriptionStatus.Active, 20, CustomerId, SubscriptionId)]
    [InlineData(SubscriptionSource.Paid, SubscriptionStatus.Ended, -5, CustomerId, SubscriptionId)]
    [InlineData(SubscriptionSource.Paid, SubscriptionStatus.Active, 20, null, SubscriptionId)]
    [InlineData(SubscriptionSource.Paid, SubscriptionStatus.Active, 20, CustomerId, null)]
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
        ProviderNotAsked();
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
        ProviderNotAsked();
    }

    [UnitTheory]
    [InlineData(BillingOutcomes.Unavailable)]
    [InlineData(BillingOutcomes.Rejected)]
    public async Task GivenTheProviderCannotOpenASession_WhenThePortalIsOpened_ThenItIsUnavailable(
        BillingOutcomes outcome)
    {
        // Arrange
        var account = await AccountAsync();
        await SubscriptionAsync(account);
        AnswerSession(outcome == BillingOutcomes.Rejected
            ? BillingResult<Uri>.Rejected("The customer does not exist.")
            : BillingResult<Uri>.Unavailable());

        // Act
        var output = await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.Equal([SubscriptionMessages.BillingUnavailable], output.Errors);
    }
}
