using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Infrastructure.Sync;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.Time.Testing;

namespace ArturRios.Mosaic.Infrastructure.Tests.Sync;

public class SubscriptionUploadAllowanceTests
{
    private const long MegaByte = 1024L * 1024;
    private const long GigaByte = 1024L * MegaByte;

    private static readonly DateTimeOffset s_now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly AsyncFakeRepository<Subscription, long> _subscriptions = new();
    private readonly Account _account = Account.Open(Guid.NewGuid(), s_now.AddDays(-30));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private SubscriptionUploadAllowance Allowance() => new(_subscriptions, new FakeTimeProvider(s_now));

    private Task SubscribeAsync(SubscriptionStatus status, DateTimeOffset? periodEndsAt, Plan plan = Plan.SyncPlus) =>
        _subscriptions.CreateAsync(new Subscription
        {
            Account = _account,
            Source = SubscriptionSource.Paid,
            Plan = plan,
            Period = BillingPeriod.Monthly,
            Status = status,
            CurrentPeriodEndsAt = periodEndsAt
        }, Token);

    [UnitFact]
    public async Task GivenAnAccountWithoutASubscription_WhenItsAllowanceIsAsked_ThenItUploadsNothingAndHasNoLimits()
    {
        // Act
        var allowance = await Allowance().ForAccountAsync(_account.PublicId, Token);

        // Assert
        Assert.Equal(new UploadAllowance(false, true, null, null), allowance);
    }

    [UnitTheory]
    [InlineData(SubscriptionStatus.Active, 10)]
    [InlineData(SubscriptionStatus.Active, -1)]
    [InlineData(SubscriptionStatus.PastDue, -10)]
    [InlineData(SubscriptionStatus.Cancelled, 5)]
    [InlineData(SubscriptionStatus.Cancelled, -1)]
    public async Task GivenASubscriptionThatAcceptsUploads_WhenItsAllowanceIsAsked_ThenItUploadsWithinThePlansLimits(
        SubscriptionStatus status, int daysToPeriodEnd)
    {
        // Arrange
        await SubscribeAsync(status, s_now.AddDays(daysToPeriodEnd));

        // Act
        var allowance = await Allowance().ForAccountAsync(_account.PublicId, Token);

        // Assert
        Assert.Equal(new UploadAllowance(true, true, 200 * MegaByte, 10 * GigaByte, "SyncPlus",
            s_now.AddDays(daysToPeriodEnd)), allowance);
    }

    [UnitFact]
    public async Task GivenAnEndedSubscription_WhenItsAllowanceIsAsked_ThenItUploadsNothing()
    {
        // Arrange
        await SubscribeAsync(SubscriptionStatus.Ended, s_now.AddDays(10));

        // Act
        var allowance = await Allowance().ForAccountAsync(_account.PublicId, Token);

        // Assert
        Assert.Equal(new UploadAllowance(false, true, null, null), allowance);
    }

    [UnitTheory]
    [InlineData(-10)]
    [InlineData(10)]
    public async Task GivenASubscriptionSuspendedForAPaymentOverdue_WhenItsAllowanceIsAsked_ThenItUploadsNothingAndSaysWhy(
        int daysToPeriodEnd)
    {
        // Arrange
        await SubscribeAsync(SubscriptionStatus.Unpaid, s_now.AddDays(daysToPeriodEnd));

        // Act
        var allowance = await Allowance().ForAccountAsync(_account.PublicId, Token);

        // Assert
        Assert.Equal(new UploadAllowance(false, true, null, null, PaymentOverdue: true), allowance);
    }

    [UnitTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenALiveGrant_WhenItsAllowanceIsAsked_ThenItSaysItIsGrantedWithItsEndOrNone(bool ends)
    {
        // Arrange
        DateTimeOffset? endsAt = ends ? s_now.AddDays(400) : null;
        await _subscriptions.CreateAsync(new Subscription
        {
            Account = _account,
            Source = SubscriptionSource.Grant,
            Plan = Plan.SyncPro,
            Status = SubscriptionStatus.Active,
            CurrentPeriodEndsAt = endsAt
        }, Token);

        // Act
        var allowance = await Allowance().ForAccountAsync(_account.PublicId, Token);

        // Assert
        Assert.True(allowance.SubscriptionActive);
        Assert.True(allowance.Granted);
        Assert.Equal("SyncPro", allowance.Plan);
        Assert.Equal(endsAt, allowance.RenewsAt);
    }

    [UnitFact]
    public async Task GivenTheSmallestPlan_WhenItsAllowanceIsAsked_ThenItsItemLimitIsFiftyMegabytes()
    {
        // Arrange
        await SubscribeAsync(SubscriptionStatus.Active, s_now.AddDays(10), Plan.Sync);

        // Act
        var allowance = await Allowance().ForAccountAsync(_account.PublicId, Token);

        // Assert
        Assert.Equal(50 * MegaByte, allowance.ItemBytes);
        Assert.Equal(1 * GigaByte, allowance.QuotaBytes);
    }

    [UnitFact]
    public async Task GivenAnotherAccountsSubscription_WhenThisAccountsAllowanceIsAsked_ThenItIsNotTaken()
    {
        // Arrange
        await SubscribeAsync(SubscriptionStatus.Active, s_now.AddDays(10));

        // Act
        var allowance = await Allowance().ForAccountAsync(Guid.NewGuid(), Token);

        // Assert
        Assert.False(allowance.SubscriptionActive);
    }
}
