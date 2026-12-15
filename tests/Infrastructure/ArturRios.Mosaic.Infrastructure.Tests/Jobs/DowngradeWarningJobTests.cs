using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Infrastructure.Jobs;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ArturRios.Mosaic.Infrastructure.Tests.Jobs;

public class DowngradeWarningJobTests
{
    private const long GigaByte = 1024L * 1024 * 1024;

    private static readonly DateTimeOffset s_now = new(2026, 12, 15, 4, 0, 0, TimeSpan.Zero);

    private readonly AsyncFakeRepository<Subscription, long> _subscriptions = new();
    private readonly Mock<ILiveConnections> _live = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private DowngradeWarningJob Job() =>
        new(_subscriptions, _live.Object, SubscriptionSettings.Default, new FakeTimeProvider(s_now),
            NullLogger<DowngradeWarningJob>.Instance);

    private async Task<Account> ScheduledAsync(int days, long storedBytes, Plan to = Plan.Sync,
        SubscriptionStatus status = SubscriptionStatus.Active)
    {
        var account = Account.Open(Guid.NewGuid(), DateTimeOffset.UnixEpoch);
        account.StoredBytes = storedBytes;
        var subscription = new Subscription
        {
            Account = account,
            Source = SubscriptionSource.Paddle,
            Plan = Plan.SyncPlus,
            Period = BillingPeriod.Monthly,
            Status = status,
            CurrentPeriodEndsAt = s_now.AddDays(days),
            UpdatedAt = s_now
        };
        subscription.Schedule(new PlanChoice(to, BillingPeriod.Monthly), s_now.AddDays(days));
        await _subscriptions.CreateAsync(subscription, Token);

        return account;
    }

    [UnitFact]
    public async Task GivenScheduledDowngradesTheDataOutgrew_WhenTheJobRuns_ThenOnlyThoseWithinTheWarningDaysAreWarned()
    {
        // Arrange
        var within = await ScheduledAsync(6, GigaByte + 5);
        await ScheduledAsync(8, GigaByte + 5);
        await ScheduledAsync(6, GigaByte);
        await ScheduledAsync(6, 200 * GigaByte, Plan.SyncPlus);
        await ScheduledAsync(6, GigaByte + 5, status: SubscriptionStatus.PastDue);

        // Act
        await Job().RunAsync(Token);

        // Assert
        _live.Verify(live => live.SubscriptionChangedAsync(within.PublicId,
            It.Is<SubscriptionView>(view => view.ScheduledChange!.ExcessBytes == 5), It.IsAny<CancellationToken>()),
            Times.Once);
        _live.VerifyNoOtherCalls();
    }
}
