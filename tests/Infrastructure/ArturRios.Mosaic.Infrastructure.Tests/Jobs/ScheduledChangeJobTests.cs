using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Infrastructure.Jobs;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Payments;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ArturRios.Mosaic.Infrastructure.Tests.Jobs;

public class ScheduledChangeJobTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 15, 4, 0, 0, TimeSpan.Zero);

    private readonly AsyncFakeRepository<Subscription, long> _subscriptions = new();
    private readonly Mock<IScheduledChangeNotice> _notice = new();

    public ScheduledChangeJobTests() =>
        _notice.Setup(notice => notice.SendAsync(It.IsAny<Subscription>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaddleUpdate(PaddleUpdateOutcome.Updated, s_now));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ScheduledChangeJob Job()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IAsyncReadOnlyRepository<Subscription, long>>(_subscriptions);
        services.AddSingleton<IAsyncRepository<Subscription, long>>(_subscriptions);
        services.AddSingleton(_notice.Object);

        return new ScheduledChangeJob(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            new FakeTimeProvider(s_now), NullLogger<ScheduledChangeJob>.Instance);
    }

    private async Task<Subscription> ScheduledAsync(TimeSpan untilRenewal,
        SubscriptionStatus status = SubscriptionStatus.Active, bool sent = false,
        SubscriptionSource source = SubscriptionSource.Paddle)
    {
        var subscription = new Subscription
        {
            Source = source,
            Plan = Plan.SyncPlus,
            Period = BillingPeriod.Monthly,
            Status = status,
            PaddleSubscriptionId = $"sub_{Guid.NewGuid():N}",
            CurrentPeriodEndsAt = s_now + untilRenewal,
            UpdatedAt = s_now
        };
        subscription.Schedule(new PlanChoice(Plan.Sync, BillingPeriod.Monthly), s_now + untilRenewal);
        subscription.ScheduledSentAt = sent ? s_now.AddDays(-1) : null;
        await _subscriptions.CreateAsync(subscription, Token);

        return subscription;
    }

    [UnitFact]
    public async Task GivenChangesScheduledForRenewalsNearAndFar_WhenTheJobRuns_ThenOnlyThoseWithinThreeDaysAreTold()
    {
        // Arrange
        var soon = await ScheduledAsync(TimeSpan.FromDays(2));
        var edge = await ScheduledAsync(PlanChanges.PaddleNotice);
        var far = await ScheduledAsync(PlanChanges.PaddleNotice + TimeSpan.FromMinutes(1));

        // Act
        await Job().RunAsync(Token);

        // Assert
        _notice.Verify(notice => notice.SendAsync(It.Is<Subscription>(x => x.Id == soon.Id), It.IsAny<CancellationToken>()),
            Times.Once);
        _notice.Verify(notice => notice.SendAsync(It.Is<Subscription>(x => x.Id == edge.Id), It.IsAny<CancellationToken>()),
            Times.Once);
        _notice.Verify(notice => notice.SendAsync(It.Is<Subscription>(x => x.Id == far.Id), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [UnitFact]
    public async Task GivenChangesPaddleWillNotTake_WhenTheJobRuns_ThenNoneIsTold()
    {
        // Arrange
        await ScheduledAsync(TimeSpan.FromDays(1), sent: true);
        await ScheduledAsync(TimeSpan.FromDays(1), SubscriptionStatus.PastDue);
        await ScheduledAsync(TimeSpan.FromDays(1), SubscriptionStatus.Cancelled);
        await ScheduledAsync(TimeSpan.FromDays(1), source: SubscriptionSource.Grant);
        await ScheduledAsync(TimeSpan.FromHours(-1));

        // Act
        await Job().RunAsync(Token);

        // Assert
        _notice.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenANoticeThatThrows_WhenTheJobRuns_ThenTheOthersAreStillTold()
    {
        // Arrange
        var first = await ScheduledAsync(TimeSpan.FromDays(1));
        await ScheduledAsync(TimeSpan.FromDays(2));
        _notice.Setup(notice => notice.SendAsync(It.Is<Subscription>(x => x.Id == first.Id), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("down"));

        // Act
        await Job().RunAsync(Token);

        // Assert
        _notice.Verify(notice => notice.SendAsync(It.IsAny<Subscription>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }
}
