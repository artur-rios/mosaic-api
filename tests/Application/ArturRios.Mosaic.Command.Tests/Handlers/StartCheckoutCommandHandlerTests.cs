using ArturRios.Billing;
using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Accounts;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Handlers;

public class StartCheckoutCommandHandlerTests
{
    private const string CheckoutId = "c4a1d2e3-0000-4000-8000-0000000000c1";

    private static readonly DateTimeOffset s_now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly Uri s_checkoutUrl = new($"https://moneta.example/checkout/{CheckoutId}");

    private readonly AsyncFakeRepository<Account, long> _accounts = new();
    private readonly AsyncFakeRepository<Subscription, long> _subscriptions = new();
    private readonly Mock<IBillingProvider> _provider = new();
    private readonly Mock<ITargetRateLimiter> _limiter = new();
    private readonly FakeTimeProvider _clock = new(s_now);

    public StartCheckoutCommandHandlerTests()
    {
        _limiter.Setup(limiter => limiter.TryAcquire(It.IsAny<string>(), It.IsAny<string>())).Returns(true);
        _limiter.Setup(limiter => limiter.WindowOf(RateLimitScopes.Checkout)).Returns(TimeSpan.FromHours(1));
        AnswerCheckout(BillingResult<CheckoutSession>.Ok(CheckoutSession.Hosted(CheckoutId, s_checkoutUrl,
            s_now.AddHours(1))));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private void AnswerCheckout(BillingResult<CheckoutSession> answer) =>
        _provider.Setup(provider => provider.CreateCheckoutAsync(It.IsAny<CheckoutRequest>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(answer);

    private StartCheckoutCommandHandler CreateHandler(bool payments = true) =>
        new(new AccountLimits(payments, null), _accounts, _subscriptions, _provider.Object, _limiter.Object, _clock,
            NullLogger<StartCheckoutCommandHandler>.Instance);

    private async Task<Account> AccountAsync(string? email = null, bool emailVerified = false)
    {
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-10));
        account.RefreshIdentity("Ada", email, emailVerified);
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
            Period = source == SubscriptionSource.Paid ? BillingPeriod.Monthly : null,
            Status = status,
            CurrentPeriodEndsAt = periodEndsAt,
            UpdatedAt = s_now
        }, Token);
    }

    private static StartCheckoutCommand Command(Account account, string? plan = "SyncPlus", string? period = "Yearly",
        DeviceKind kind = DeviceKind.Full) =>
        new() { AccountId = account.PublicId, DeviceKind = kind, Plan = plan, Period = period };

    [UnitFact]
    public async Task GivenAnAccountWithoutASubscriptionOrEmail_WhenACheckoutIsStarted_ThenTheProviderIsAskedForThePlanWithOnlyThePublicId()
    {
        // Arrange
        var account = await AccountAsync();
        CheckoutRequest? sent = null;
        string? key = null;
        _provider.Setup(provider => provider.CreateCheckoutAsync(It.IsAny<CheckoutRequest>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Callback<CheckoutRequest, string, CancellationToken>((request, idempotencyKey, _) =>
            {
                sent = request;
                key = idempotencyKey;
            })
            .ReturnsAsync(BillingResult<CheckoutSession>.Ok(CheckoutSession.Hosted(CheckoutId, s_checkoutUrl, null)));

        // Act
        var output = await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([SubscriptionMessages.CheckoutStarted], output.Messages);
        Assert.Equal(CheckoutId, output.Data!.CheckoutId);
        Assert.Equal(s_checkoutUrl.AbsoluteUri, output.Data.CheckoutUrl);
        Assert.Equal(CheckoutKinds.Subscription, sent!.Kind);
        Assert.Equal("syncplus", sent.Code);
        Assert.Equal(BillingCycles.Yearly, sent.Cycle);
        Assert.Equal(account.PublicId.ToString("D"), sent.Reference);
        Assert.Equal(CheckoutStyles.Hosted, sent.Style);
        Assert.Null(sent.CustomerEmail);
        Assert.Null(sent.CustomerId);
        Assert.False(string.IsNullOrEmpty(key));
        _limiter.Verify(limiter => limiter.TryAcquire(RateLimitScopes.Checkout, account.PublicId.ToString()), Times.Once);
    }

    [UnitFact]
    public async Task GivenAnAccountWithAVerifiedEmail_WhenACheckoutIsStarted_ThenTheProviderIsGivenThatEmailAndNoCustomer()
    {
        // Arrange
        var account = await AccountAsync("ada@example.com", emailVerified: true);
        CheckoutRequest? sent = null;
        _provider.Setup(provider => provider.CreateCheckoutAsync(It.IsAny<CheckoutRequest>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Callback<CheckoutRequest, string, CancellationToken>((request, _, _) => sent = request)
            .ReturnsAsync(BillingResult<CheckoutSession>.Ok(CheckoutSession.Hosted(CheckoutId, s_checkoutUrl, null)));

        // Act
        var output = await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal("ada@example.com", sent!.CustomerEmail);
        Assert.Null(sent.CustomerId);
        Assert.Equal(account.PublicId.ToString("D"), sent.Reference);
    }

    [UnitFact]
    public async Task GivenAnAccountWhoseEmailIsNotVerified_WhenACheckoutIsStarted_ThenTheProviderIsGivenNoEmail()
    {
        // Arrange
        var account = await AccountAsync("ada@example.com", emailVerified: false);
        CheckoutRequest? sent = null;
        _provider.Setup(provider => provider.CreateCheckoutAsync(It.IsAny<CheckoutRequest>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Callback<CheckoutRequest, string, CancellationToken>((request, _, _) => sent = request)
            .ReturnsAsync(BillingResult<CheckoutSession>.Ok(CheckoutSession.Hosted(CheckoutId, s_checkoutUrl, null)));

        // Act
        var output = await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Null(sent!.CustomerEmail);
        Assert.Null(sent.CustomerId);
    }

    [UnitTheory]
    [InlineData(SubscriptionSource.Paid, SubscriptionStatus.Ended, null)]
    [InlineData(SubscriptionSource.Grant, SubscriptionStatus.Ended, -1)]
    [InlineData(SubscriptionSource.Grant, SubscriptionStatus.Active, -1)]
    public async Task GivenASubscriptionThatIsNoLongerLive_WhenACheckoutIsStarted_ThenItStarts(
        SubscriptionSource source, SubscriptionStatus status, int? daysToEnd)
    {
        // Arrange
        var account = await AccountAsync();
        await SubscriptionAsync(account, source, status, daysToEnd is { } days ? s_now.AddDays(days) : null);

        // Act
        var output = await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
    }

    [UnitTheory]
    [InlineData(SubscriptionSource.Paid, SubscriptionStatus.Active, 10)]
    [InlineData(SubscriptionSource.Paid, SubscriptionStatus.PastDue, 10)]
    [InlineData(SubscriptionSource.Paid, SubscriptionStatus.Cancelled, 10)]
    [InlineData(SubscriptionSource.Paid, SubscriptionStatus.Cancelled, -3)]
    [InlineData(SubscriptionSource.Grant, SubscriptionStatus.Active, null)]
    public async Task GivenALiveSubscriptionOrGrant_WhenACheckoutIsStarted_ThenItIsRefusedAndTheProviderIsNotAsked(
        SubscriptionSource source, SubscriptionStatus status, int? daysToEnd)
    {
        // Arrange
        var account = await AccountAsync();
        await SubscriptionAsync(account, source, status, daysToEnd is { } days ? s_now.AddDays(days) : null);

        // Act
        var output = await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.Equal([SubscriptionMessages.SubscriptionLive], output.Errors);
        _provider.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenAnUnpaidSubscription_WhenACheckoutIsStarted_ThenItIsRefusedToBePaidInstead()
    {
        // Arrange
        var account = await AccountAsync();
        await SubscriptionAsync(account, SubscriptionSource.Paid, SubscriptionStatus.Unpaid, s_now.AddDays(-5));

        // Act
        var output = await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.Equal([SubscriptionMessages.SubscriptionUnpaid], output.Errors);
        _provider.VerifyNoOtherCalls();
        _limiter.VerifyNoOtherCalls();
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
        _provider.VerifyNoOtherCalls();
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
        _provider.VerifyNoOtherCalls();
    }

    [UnitTheory]
    [InlineData(null, "Yearly")]
    [InlineData("SyncPlus", null)]
    [InlineData("syncplus", "Yearly")]
    [InlineData("SyncPlus", "Weekly")]
    [InlineData("1", "Yearly")]
    public async Task GivenAPlanOrPeriodNotSold_WhenACheckoutIsStarted_ThenItIsRefused(string? plan, string? period)
    {
        // Arrange
        var account = await AccountAsync();

        // Act
        var output = await CreateHandler().HandleAsync(Command(account, plan, period), Token);

        // Assert
        Assert.Equal([SubscriptionMessages.PlanInvalid], output.Errors);
        _provider.VerifyNoOtherCalls();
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
    }

    [UnitFact]
    public async Task GivenTheAccountSpentItsBudget_WhenACheckoutIsStarted_ThenItIsRefusedForAWhile()
    {
        // Arrange
        var account = await AccountAsync();
        _limiter.Setup(limiter => limiter.TryAcquire(It.IsAny<string>(), It.IsAny<string>())).Returns(false);

        // Act
        var output = await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.IsAssignableFrom<IRateLimitedOutput>(output);
        Assert.Equal([IdentityMessages.TooManyAttempts], output.Errors);
        _provider.VerifyNoOtherCalls();
    }

    [UnitTheory]
    [InlineData(BillingOutcomes.Unavailable)]
    [InlineData(BillingOutcomes.Rejected)]
    public async Task GivenTheProviderNotStartingIt_WhenACheckoutIsStarted_ThenPaymentsAreUnavailable(
        BillingOutcomes outcome)
    {
        // Arrange
        var account = await AccountAsync();
        AnswerCheckout(outcome == BillingOutcomes.Rejected
            ? BillingResult<CheckoutSession>.Rejected(BillingErrorCodes.UnknownPlan)
            : BillingResult<CheckoutSession>.Unavailable());

        // Act
        var output = await CreateHandler().HandleAsync(Command(account), Token);

        // Assert
        Assert.Equal([SubscriptionMessages.BillingUnavailable], output.Errors);
    }
}
