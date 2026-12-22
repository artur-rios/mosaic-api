using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Query.Handlers;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ArturRios.Mosaic.Query.Tests.Handlers;

public class GetSubscriptionQueryHandlerTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly AsyncFakeRepository<Account, long> _accounts = new();
    private readonly AsyncFakeRepository<Subscription, long> _subscriptions = new();
    private readonly Mock<IUploadAllowance> _allowance = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private GetSubscriptionQueryHandler Handler(UploadAllowance allowance)
    {
        _allowance.Setup(x => x.ForAccountAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(allowance);

        return new GetSubscriptionQueryHandler(_accounts, _subscriptions, _allowance.Object, SubscriptionSettings.Default,
            new FakeTimeProvider(s_now));
    }

    private async Task<Account> AccountAsync(long storedBytes = 0)
    {
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-30));
        account.StoredBytes = storedBytes;
        await _accounts.CreateAsync(account, Token);

        return account;
    }

    private static GetSubscriptionQuery Query(Account account, DeviceKind kind = DeviceKind.Full) =>
        new() { AccountId = account.PublicId, DeviceKind = kind };

    [UnitFact]
    public async Task GivenAnAccountWithAScheduledDowngrade_WhenItReadsItsSubscription_ThenItGetsItWithTheChangeAndLimits()
    {
        // Arrange
        var account = await AccountAsync(storedBytes: 4096);
        await _subscriptions.CreateAsync(new Subscription
        {
            Account = account,
            AccountId = account.Id,
            Source = SubscriptionSource.Paid,
            Plan = Plan.SyncPro,
            Period = BillingPeriod.Yearly,
            Status = SubscriptionStatus.Active,
            CurrentPeriodEndsAt = s_now.AddDays(100),
            ScheduledPlan = Plan.SyncPlus,
            ScheduledPeriod = BillingPeriod.Monthly,
            ProviderSubscriptionId = "c4a1d2e3-0000-4000-8000-0000000000b1"
        }, Token);

        // Act
        var output = await Handler(new UploadAllowance(true, true, 200, 10000, "SyncPro", s_now.AddDays(100)))
            .HandleAsync(Query(account), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([SubscriptionMessages.SubscriptionRead], output.Messages);
        var read = output.Data!;
        Assert.True(read.PaymentsEnabled);
        var subscription = read.Subscription!;
        Assert.Equal("Paid", subscription.Source);
        Assert.Equal("SyncPro", subscription.Plan);
        Assert.Equal("Yearly", subscription.Period);
        Assert.Equal("Active", subscription.Status);
        Assert.True(subscription.Active);
        Assert.Equal(s_now.AddDays(100), subscription.CurrentPeriodEndsAt);
        Assert.Equal("SyncPlus", subscription.ScheduledChange!.Plan);
        Assert.Equal("Monthly", subscription.ScheduledChange.Period);
        Assert.Equal(s_now.AddDays(100), subscription.ScheduledChange.EffectiveAt);
        Assert.Null(read.VaultDeletesAt);
        Assert.Equal(4096, read.Limits.StoredBytes);
        Assert.Equal(10000, read.Limits.QuotaBytes);
        Assert.Equal(200, read.Limits.ItemBytes);
    }

    [UnitFact]
    public async Task GivenAnAccountWithoutASubscription_WhenItReadsIt_ThenThereIsNoneAndNoLimits()
    {
        // Arrange
        var account = await AccountAsync();

        // Act
        var output = await Handler(new UploadAllowance(false, true, null, null)).HandleAsync(Query(account), Token);

        // Assert
        Assert.True(output.Success);
        Assert.True(output.Data!.PaymentsEnabled);
        Assert.Null(output.Data.Subscription);
        Assert.Null(output.Data.Limits.QuotaBytes);
    }

    [UnitFact]
    public async Task GivenASubscriptionSuspendedForAPaymentOverdue_WhenItIsRead_ThenItShowsUnpaidWithNoDeletionDate()
    {
        // Arrange
        var account = await AccountAsync();
        await _subscriptions.CreateAsync(new Subscription
        {
            Account = account,
            AccountId = account.Id,
            Source = SubscriptionSource.Paid,
            Plan = Plan.Sync,
            Period = BillingPeriod.Monthly,
            Status = SubscriptionStatus.Unpaid,
            CurrentPeriodEndsAt = s_now.AddDays(-9)
        }, Token);

        // Act
        var output = await Handler(new UploadAllowance(false, true, null, null, PaymentOverdue: true))
            .HandleAsync(Query(account), Token);

        // Assert
        Assert.Equal("Unpaid", output.Data!.Subscription!.Status);
        Assert.False(output.Data.Subscription.Active);
        Assert.Null(output.Data.VaultDeletesAt);
    }

    [UnitFact]
    public async Task GivenAnEndedSubscription_WhenItIsRead_ThenItShowsEndedAndTheVaultsDeletionDate()
    {
        // Arrange
        var account = await AccountAsync();
        account.VaultDeletesAt = s_now.AddDays(29);
        await _subscriptions.CreateAsync(new Subscription
        {
            Account = account,
            AccountId = account.Id,
            Source = SubscriptionSource.Paid,
            Plan = Plan.Sync,
            Period = BillingPeriod.Monthly,
            Status = SubscriptionStatus.Ended,
            CurrentPeriodEndsAt = s_now.AddDays(-1)
        }, Token);

        // Act
        var output = await Handler(new UploadAllowance(false, true, null, null)).HandleAsync(Query(account), Token);

        // Assert
        Assert.Equal("Ended", output.Data!.Subscription!.Status);
        Assert.False(output.Data.Subscription.Active);
        Assert.Equal(s_now.AddDays(29), output.Data.VaultDeletesAt);
    }

    [UnitFact]
    public async Task GivenAServerWithoutPayments_WhenTheSubscriptionIsRead_ThenItSaysSoWithTheConfiguredLimits()
    {
        // Arrange
        var account = await AccountAsync(storedBytes: 10);

        // Act
        var output = await Handler(new UploadAllowance(true, false, 100, 5000)).HandleAsync(Query(account), Token);

        // Assert
        Assert.False(output.Data!.PaymentsEnabled);
        Assert.Null(output.Data.Subscription);
        Assert.Equal(5000, output.Data.Limits.QuotaBytes);
        Assert.Equal(100, output.Data.Limits.ItemBytes);
    }

    [UnitFact]
    public async Task GivenAnAgentDevice_WhenItReadsTheSubscription_ThenItIsRefused()
    {
        // Arrange
        var account = await AccountAsync();

        // Act
        var output = await Handler(new UploadAllowance(false, true, null, null))
            .HandleAsync(Query(account, DeviceKind.Agent), Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([SubscriptionMessages.AgentDeviceRefused], output.Errors);
    }

    [UnitFact]
    public async Task GivenAnAccountThatNoLongerExists_WhenItsSubscriptionIsRead_ThenItIsNotFound()
    {
        // Act
        var output = await Handler(new UploadAllowance(false, true, null, null))
            .HandleAsync(new GetSubscriptionQuery { AccountId = Guid.NewGuid() }, Token);

        // Assert
        Assert.Equal([AccountMessages.AccountNotFound], output.Errors);
    }

    [UnitFact]
    public async Task GivenAGrantPastItsEndNotYetMarkedEnded_WhenItIsRead_ThenItShowsEndedWithTheDateTheJobWillSet()
    {
        // Arrange
        var account = await AccountAsync();
        await _subscriptions.CreateAsync(new Subscription
        {
            Account = account,
            AccountId = account.Id,
            Source = SubscriptionSource.Grant,
            Plan = Plan.Sync,
            Status = SubscriptionStatus.Active,
            CurrentPeriodEndsAt = s_now.AddHours(-3)
        }, Token);

        // Act
        var output = await Handler(new UploadAllowance(false, true, null, null)).HandleAsync(Query(account), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal("Ended", output.Data!.Subscription!.Status);
        Assert.False(output.Data.Subscription.Active);
        Assert.Equal(s_now.AddHours(-3), output.Data.Subscription.CurrentPeriodEndsAt);
        Assert.Equal(s_now.AddHours(-3).AddDays(30), output.Data.VaultDeletesAt);
        Assert.Null(output.Data.VaultDeletedAt);
    }

    [UnitFact]
    public async Task GivenACancelledPaidSubscriptionPastItsPeriod_WhenItIsRead_ThenItShowsCancelledUntilTheProviderEndsIt()
    {
        // Arrange
        var account = await AccountAsync();
        await _subscriptions.CreateAsync(new Subscription
        {
            Account = account,
            AccountId = account.Id,
            Source = SubscriptionSource.Paid,
            Plan = Plan.Sync,
            Period = BillingPeriod.Monthly,
            Status = SubscriptionStatus.Cancelled,
            CurrentPeriodEndsAt = s_now.AddHours(-3),
            ProviderSubscriptionId = "c4a1d2e3-0000-4000-8000-0000000000b1"
        }, Token);

        // Act
        var output = await Handler(new UploadAllowance(true, true, null, null)).HandleAsync(Query(account), Token);

        // Assert
        Assert.Equal("Cancelled", output.Data!.Subscription!.Status);
        Assert.True(output.Data.Subscription.Active);
        Assert.Null(output.Data.VaultDeletesAt);
    }

    [UnitFact]
    public async Task GivenAnAccountWhoseVaultWasDeleted_WhenItReadsItsSubscription_ThenItGetsWhenItWasDeleted()
    {
        // Arrange
        var account = await AccountAsync();
        account.VaultDeletedAt = s_now.AddDays(-2);
        await _subscriptions.CreateAsync(new Subscription
        {
            Account = account,
            AccountId = account.Id,
            Source = SubscriptionSource.Paid,
            Plan = Plan.Sync,
            Period = BillingPeriod.Monthly,
            Status = SubscriptionStatus.Ended,
            CurrentPeriodEndsAt = s_now.AddDays(-32),
            ProviderSubscriptionId = "c4a1d2e3-0000-4000-8000-0000000000b1"
        }, Token);

        // Act
        var output = await Handler(new UploadAllowance(false, true, null, null)).HandleAsync(Query(account), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal("Ended", output.Data!.Subscription!.Status);
        Assert.Null(output.Data.VaultDeletesAt);
        Assert.Equal(s_now.AddDays(-2), output.Data.VaultDeletedAt);
    }
}
