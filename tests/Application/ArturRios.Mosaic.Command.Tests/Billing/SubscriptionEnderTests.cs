using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mosaic.Command.Billing;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Billing;

public class SubscriptionEnderTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 15, 3, 0, 0, TimeSpan.Zero);

    private readonly AsyncFakeRepository<Account, long> _accounts = new();
    private readonly AsyncFakeRepository<Subscription, long> _subscriptions = new();
    private readonly RecordingUnitOfWork _unitOfWork = new();
    private readonly Mock<ILiveConnections> _live = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private SubscriptionEnder Ender(IAsyncRepository<Subscription, long>? subscriptions = null) =>
        new(_accounts, subscriptions ?? _subscriptions, _unitOfWork, SubscriptionSettings.Default, _live.Object,
            new FakeTimeProvider(s_now), NullLogger<SubscriptionEnder>.Instance);

    private async Task<(Account, Subscription)> SubscriptionAsync(SubscriptionStatus status, DateTimeOffset? periodEndsAt,
        SubscriptionSource source = SubscriptionSource.Paid)
    {
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-60));
        await _accounts.CreateAsync(account, Token);
        var subscription = new Subscription
        {
            Account = account,
            AccountId = account.Id,
            Source = source,
            Plan = Plan.SyncPlus,
            Period = source == SubscriptionSource.Paid ? BillingPeriod.Monthly : null,
            Status = status,
            ProviderSubscriptionId = source == SubscriptionSource.Paid ? "c4a1d2e3-0000-4000-8000-0000000000b1" : null,
            CurrentPeriodEndsAt = periodEndsAt
        };
        await _subscriptions.CreateAsync(subscription, Token);

        return (account, subscription);
    }

    [UnitFact]
    public async Task GivenACancelledSubscriptionTheProviderEnded_WhenItIsEnded_ThenItIsSavedEndedWithTheVaultDatedAndAnnounced()
    {
        // Arrange
        var (account, subscription) = await SubscriptionAsync(SubscriptionStatus.Cancelled, s_now.AddHours(-2));

        // Act
        var outcome = await Ender().EndAsProviderEndedAsync(account.PublicId, Token);

        // Assert
        Assert.Equal(SubscriptionEndOutcome.Ended, outcome);
        Assert.Equal(SubscriptionStatus.Ended, subscription.Status);
        Assert.Equal(s_now.AddHours(-2), subscription.CurrentPeriodEndsAt);
        Assert.Equal(s_now.AddHours(-2).AddDays(SubscriptionSettings.DefaultVaultRetentionDays), account.VaultDeletesAt);
        Assert.Equal(1, _unitOfWork.Transactions);
        Assert.False(_unitOfWork.RolledBack);
        _live.Verify(live => live.SubscriptionChangedAsync(account.PublicId,
            It.Is<SubscriptionView>(view => view.Status == "Ended" && !view.Active), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [UnitFact]
    public async Task GivenAGrantPastItsEndDate_WhenItIsEnded_ThenItEnds()
    {
        // Arrange
        var (account, subscription) = await SubscriptionAsync(SubscriptionStatus.Active, s_now.AddDays(-1),
            SubscriptionSource.Grant);

        // Act
        var outcome = await Ender().EndAsync(account.PublicId, Token);

        // Assert
        Assert.Equal(SubscriptionEndOutcome.Ended, outcome);
        Assert.Equal(SubscriptionStatus.Ended, subscription.Status);
        Assert.Equal(s_now.AddDays(29), account.VaultDeletesAt);
    }

    [UnitTheory]
    [InlineData(SubscriptionSource.Paid, SubscriptionStatus.PastDue, -20)]
    [InlineData(SubscriptionSource.Paid, SubscriptionStatus.Active, -1)]
    [InlineData(SubscriptionSource.Paid, SubscriptionStatus.Cancelled, -1)]
    [InlineData(SubscriptionSource.Paid, SubscriptionStatus.Unpaid, -9)]
    [InlineData(SubscriptionSource.Grant, SubscriptionStatus.Active, 1)]
    [InlineData(SubscriptionSource.Grant, SubscriptionStatus.Ended, -1)]
    public async Task GivenASubscriptionNotPastItsEnd_WhenItIsEnded_ThenNothingChanges(SubscriptionSource source,
        SubscriptionStatus status, int days)
    {
        // Arrange
        var (account, subscription) = await SubscriptionAsync(status, s_now.AddDays(days), source);

        // Act
        var outcome = await Ender().EndAsync(account.PublicId, Token);

        // Assert
        Assert.Equal(SubscriptionEndOutcome.NotDue, outcome);
        Assert.Equal(status, subscription.Status);
        Assert.Null(account.VaultDeletesAt);
        Assert.Equal(0, _unitOfWork.Transactions);
        _live.VerifyNoOtherCalls();
    }

    [UnitTheory]
    [InlineData(SubscriptionStatus.PastDue)]
    [InlineData(SubscriptionStatus.Unpaid)]
    public async Task GivenAPastDueOrUnpaidSubscriptionTheProviderEnded_WhenItIsEnded_ThenItEndsNowWithTheVaultDatedFromNow(
        SubscriptionStatus status)
    {
        // Arrange
        var (account, subscription) = await SubscriptionAsync(status, s_now.AddDays(-20));

        // Act
        var outcome = await Ender().EndAsProviderEndedAsync(account.PublicId, Token);

        // Assert
        Assert.Equal(SubscriptionEndOutcome.Ended, outcome);
        Assert.Equal(SubscriptionStatus.Ended, subscription.Status);
        Assert.Equal(s_now, subscription.CurrentPeriodEndsAt);
        Assert.Equal(s_now.AddDays(SubscriptionSettings.DefaultVaultRetentionDays), account.VaultDeletesAt);
        _live.Verify(live => live.SubscriptionChangedAsync(account.PublicId,
            It.Is<SubscriptionView>(view => view.Status == "Ended"), It.IsAny<CancellationToken>()), Times.Once);
    }

    [UnitTheory]
    [InlineData(SubscriptionSource.Paid, SubscriptionStatus.Active)]
    [InlineData(SubscriptionSource.Paid, SubscriptionStatus.Ended)]
    [InlineData(SubscriptionSource.Grant, SubscriptionStatus.Active)]
    public async Task GivenASubscriptionActiveEndedOrGranted_WhenItIsEndedAsTheProviderEndedIt_ThenNothingChanges(
        SubscriptionSource source, SubscriptionStatus status)
    {
        // Arrange
        var (account, subscription) = await SubscriptionAsync(status, s_now.AddDays(-2), source);

        // Act
        var outcome = await Ender().EndAsProviderEndedAsync(account.PublicId, Token);

        // Assert
        Assert.Equal(SubscriptionEndOutcome.NotDue, outcome);
        Assert.Equal(status, subscription.Status);
        Assert.Equal(0, _unitOfWork.Transactions);
    }

    [UnitFact]
    public async Task GivenAnAccountWithoutASubscription_WhenItIsEnded_ThenNothingIsDue()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_now);
        await _accounts.CreateAsync(account, Token);

        // Act
        var outcome = await Ender().EndAsync(account.PublicId, Token);

        // Assert
        Assert.Equal(SubscriptionEndOutcome.NotDue, outcome);
    }

    [UnitFact]
    public async Task GivenARenewalSavedWhileItWasEnded_WhenTheEndIsSaved_ThenTheRenewalWinsAndNothingIsEnded()
    {
        // Arrange
        var (account, subscription) = await SubscriptionAsync(SubscriptionStatus.Cancelled, s_now.AddHours(-1));
        // The provider's event of a new period, saved first: what the database holds when the end's save is refused.
        var racing = new FlakyUpdates<Subscription>(_subscriptions, RelationalErrors.ConcurrencyMessage, 1, () =>
        {
            subscription.Status = SubscriptionStatus.Active;
            subscription.CurrentPeriodEndsAt = s_now.AddDays(30);
            account.VaultDeletesAt = null;
        });

        // Act
        var outcome = await Ender(racing).EndAsProviderEndedAsync(account.PublicId, Token);

        // Assert
        Assert.Equal(SubscriptionEndOutcome.NotDue, outcome);
        Assert.Equal(SubscriptionStatus.Active, subscription.Status);
        Assert.Null(account.VaultDeletesAt);
        Assert.Equal(1, racing.Updates);
        _live.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenAnUnrelatedChangeSavedMeanwhile_WhenTheEndIsSaved_ThenItIsReadAgainAndEnded()
    {
        // Arrange
        var (account, subscription) = await SubscriptionAsync(SubscriptionStatus.Cancelled, s_now.AddHours(-1));
        var racing = new FlakyUpdates<Subscription>(_subscriptions, RelationalErrors.ConcurrencyMessage, 1, () =>
        {
            subscription.Status = SubscriptionStatus.Cancelled;
            subscription.CurrentPeriodEndsAt = s_now.AddHours(-1);
            account.VaultDeletesAt = null;
        });

        // Act
        var outcome = await Ender(racing).EndAsProviderEndedAsync(account.PublicId, Token);

        // Assert
        Assert.Equal(SubscriptionEndOutcome.Ended, outcome);
        Assert.Equal(2, racing.Updates);
        Assert.Equal(SubscriptionStatus.Ended, subscription.Status);
    }

    [UnitFact]
    public async Task GivenASaveThatKeepsFailing_WhenItIsEnded_ThenItIsUnavailable()
    {
        // Arrange
        var (account, _) = await SubscriptionAsync(SubscriptionStatus.Cancelled, s_now.AddHours(-1));
        var failing = new FailingUpdates<Subscription>(_subscriptions, RelationalErrors.GenericMessage);

        // Act
        var outcome = await Ender(failing).EndAsProviderEndedAsync(account.PublicId, Token);

        // Assert
        Assert.Equal(SubscriptionEndOutcome.Unavailable, outcome);
        Assert.True(_unitOfWork.RolledBack);
        _live.VerifyNoOtherCalls();
    }
}
