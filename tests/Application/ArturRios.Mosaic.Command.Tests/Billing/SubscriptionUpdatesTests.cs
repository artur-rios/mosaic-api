using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mosaic.Command.Billing;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.Time.Testing;

namespace ArturRios.Mosaic.Command.Tests.Billing;

public class SubscriptionUpdatesTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly AsyncFakeRepository<Subscription, long> _subscriptions = new();
    private readonly FakeTimeProvider _clock = new(s_now);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<Subscription> SubscriptionAsync()
    {
        var subscription = new Subscription
        {
            AccountId = 1,
            Source = SubscriptionSource.Paid,
            Plan = Plan.SyncPlus,
            Period = BillingPeriod.Monthly,
            Status = SubscriptionStatus.Active,
            UpdatedAt = s_now.AddDays(-3)
        };
        await _subscriptions.CreateAsync(subscription, Token);

        return subscription;
    }

    [UnitFact]
    public async Task GivenAChangeThatApplies_WhenSaved_ThenItIsSavedWithTheClock()
    {
        // Arrange
        var subscription = await SubscriptionAsync();

        // Act
        var saved = await SubscriptionUpdates.SaveAsync(_subscriptions, subscription, x =>
        {
            x.Plan = Plan.Sync;

            return true;
        }, _clock);

        // Assert
        Assert.Same(subscription, saved);
        Assert.Equal(Plan.Sync, subscription.Plan);
        Assert.Equal(s_now, subscription.UpdatedAt);
    }

    [UnitFact]
    public async Task GivenAChangeThatNoLongerApplies_WhenSaved_ThenNothingIsSaved()
    {
        // Arrange
        var subscription = await SubscriptionAsync();
        var failing = new FailingUpdates<Subscription>(_subscriptions, RelationalErrors.ConcurrencyMessage);

        // Act
        var saved = await SubscriptionUpdates.SaveAsync(failing, subscription, _ => false, _clock);

        // Assert
        Assert.Null(saved);
        Assert.Equal(0, failing.Updates);
    }

    [UnitFact]
    public async Task GivenAnEventSavedFirst_WhenSaved_ThenItIsReadAgainAndTheChangeAskedAgain()
    {
        // Arrange
        var subscription = await SubscriptionAsync();
        var racing = new FlakyUpdates<Subscription>(_subscriptions, RelationalErrors.ConcurrencyMessage, 1,
            () => subscription.Status = SubscriptionStatus.PastDue);
        var asked = new List<SubscriptionStatus>();

        // Act
        var saved = await SubscriptionUpdates.SaveAsync(racing, subscription, x =>
        {
            asked.Add(x.Status);

            return true;
        }, _clock);

        // Assert
        Assert.NotNull(saved);
        Assert.Equal([SubscriptionStatus.Active, SubscriptionStatus.PastDue], asked);
        Assert.Equal(2, racing.Updates);
    }

    [UnitTheory]
    [InlineData(true, SubscriptionUpdates.SaveAttempts)]
    [InlineData(false, 1)]
    public async Task GivenASaveThatKeepsFailing_WhenSaved_ThenItGivesUp(bool concurrency, int updates)
    {
        // Arrange
        var subscription = await SubscriptionAsync();
        var failing = new FailingUpdates<Subscription>(_subscriptions,
            concurrency ? RelationalErrors.ConcurrencyMessage : RelationalErrors.GenericMessage);

        // Act
        var saved = await SubscriptionUpdates.SaveAsync(failing, subscription, _ => true, _clock);

        // Assert
        Assert.Null(saved);
        Assert.Equal(updates, failing.Updates);
    }
}
