using System.Diagnostics.Metrics;
using ArturRios.Mosaic.Infrastructure.Jobs;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Logging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace ArturRios.Mosaic.Infrastructure.Tests.Jobs;

public sealed class TrashPurgeJobTests : IDisposable
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 7, 3, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _clock = new(s_now);
    private readonly RecordingLogger<TrashPurgeJob> _logger = new();
    private readonly FakeFinder _finder = new();
    private readonly RecordingDeleter _deleter = new();
    private readonly List<(string By, string Outcome)> _measured = [];
    private readonly MeterListener _listener = new();
    private readonly ServiceProvider _services;

    public TrashPurgeJobTests()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IExpiredTrashFinder>(_finder);
        services.AddScoped<ScopeMarker>();
        services.AddScoped<IItemDeleter>(provider => _deleter.In(provider.GetRequiredService<ScopeMarker>()));
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == MosaicMetrics.MeterName && instrument.Name == "mosaic.sync.deletions")
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            var by = tags.ToArray().Single(tag => tag.Key == "by").Value as string;
            var outcome = tags.ToArray().Single(tag => tag.Key == "outcome").Value as string;

            lock (_measured)
            {
                _measured.Add((by!, outcome!));
            }
        });
        _listener.Start();
    }

    public void Dispose()
    {
        _listener.Dispose();
        _services.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private TrashPurgeJob Job(TrashSettings? settings = null) =>
        new(_services.GetRequiredService<IServiceScopeFactory>(), settings ?? TrashSettings.Default, _clock, _logger);

    private static List<ExpiredItem> Expired(int count) =>
        [.. Enumerable.Range(1, count).Select(index => new ExpiredItem(index * 3, Guid.NewGuid(), Guid.NewGuid()))];

    private void NothingOfTheItemsWasLogged(IEnumerable<ExpiredItem> items)
    {
        foreach (var entry in _logger.Entries)
        {
            var text = entry.ToString();

            foreach (var item in items)
            {
                Assert.DoesNotContain(item.ItemId.ToString(), text);
                Assert.DoesNotContain(item.AccountId.ToString(), text);
            }
        }
    }

    [UnitFact]
    public void GivenTheJob_WhenItIsNamed_ThenItIsTheTrashPurge()
    {
        // Act & Assert
        Assert.Equal("trash-purge", Job().Name);
    }

    [UnitFact]
    public async Task GivenExpiredItemsOfSeveralAccounts_WhenTheJobRuns_ThenEachIsDeletedForEveryDeviceWithTheRetentionAsItsBound()
    {
        // Arrange
        var expired = Expired(3);
        _finder.Items.AddRange(expired);

        // Act
        await Job().RunAsync(Token);

        // Assert
        var bound = new DateTimeOffset(2026, 11, 7, 3, 0, 0, TimeSpan.Zero);
        Assert.Equal(expired.Select(item => new ItemDeletionRequest(item.AccountId, item.ItemId, null, bound)),
            _deleter.Requests);
        Assert.All(_finder.Calls, call => Assert.Equal(bound, call.Bound));
    }

    [UnitFact]
    public async Task GivenAnotherRetention_WhenTheJobRuns_ThenItIsTheBound()
    {
        // Arrange
        _finder.Items.AddRange(Expired(1));

        // Act
        await Job(new TrashSettings(TimeSpan.FromDays(7))).RunAsync(Token);

        // Assert
        var bound = s_now.AddDays(-7);
        Assert.Equal(bound, Assert.Single(_finder.Calls).Bound);
        Assert.Equal(bound, Assert.Single(_deleter.Requests).TrashedBefore);
    }

    [UnitFact]
    public async Task GivenMoreExpiredItemsThanABatch_WhenTheJobRuns_ThenItWalksThemInBatchesAfterTheLastOneSeen()
    {
        // Arrange
        var expired = Expired(TrashPurgeJob.BatchSize * 2 + 5);
        _finder.Items.AddRange(expired);

        // Act
        await Job().RunAsync(Token);

        // Assert
        Assert.Equal(expired.Count, _deleter.Requests.Count);
        Assert.Equal([0L, expired[TrashPurgeJob.BatchSize - 1].Key, expired[TrashPurgeJob.BatchSize * 2 - 1].Key],
            _finder.Calls.Select(call => call.After));
        Assert.All(_finder.Calls, call => Assert.Equal(TrashPurgeJob.BatchSize, call.Count));
    }

    [UnitFact]
    public async Task GivenExactlyABatch_WhenTheJobRuns_ThenItAsksOnceMoreAndStopsAtAnEmptyBatch()
    {
        // Arrange
        var expired = Expired(TrashPurgeJob.BatchSize);
        _finder.Items.AddRange(expired);

        // Act
        await Job().RunAsync(Token);

        // Assert
        Assert.Equal(expired.Count, _deleter.Requests.Count);
        Assert.Equal([0L, expired[^1].Key], _finder.Calls.Select(call => call.After));
    }

    [UnitFact]
    public async Task GivenNothingExpired_WhenTheJobRuns_ThenNothingIsDeletedAndItSaysSo()
    {
        // Act
        await Job().RunAsync(Token);

        // Assert
        Assert.Empty(_deleter.Requests);
        var summary = LogAssert.Single(_logger.Entries, LogLevel.Information);
        Assert.Equal(0, summary.GetProperty("Purged"));
        Assert.Equal(0, summary.GetProperty("Skipped"));
        Assert.Equal(0, summary.GetProperty("Failed"));
    }

    [UnitFact]
    public async Task GivenEachItemDeleted_WhenTheJobRuns_ThenEveryDeletionHasADependencyScopeOfItsOwn()
    {
        // Arrange
        _finder.Items.AddRange(Expired(3));

        // Act
        await Job().RunAsync(Token);

        // Assert: a fresh database context each, as a device's request has, however many items the run deletes.
        Assert.Equal(3, _deleter.Scopes.Distinct().Count());
        Assert.All(_deleter.Scopes, scope => Assert.True(scope.Disposed));
    }

    [UnitFact]
    public async Task GivenAContentThatCannotBeErased_WhenTheJobRuns_ThenTheOthersGoOnTheFailureIsLoggedWithoutTheItemAndCounted()
    {
        // Arrange
        var expired = Expired(3);
        _finder.Items.AddRange(expired);
        _deleter.Outcomes[expired[0].ItemId] = ItemDeletionOutcome.Unavailable;

        // Act
        await Job().RunAsync(Token);

        // Assert
        Assert.Equal(3, _deleter.Requests.Count);
        var summary = LogAssert.Single(_logger.Entries, LogLevel.Warning);
        Assert.Equal(2, summary.GetProperty("Purged"));
        Assert.Equal(0, summary.GetProperty("Skipped"));
        Assert.Equal(1, summary.GetProperty("Failed"));
        NothingOfTheItemsWasLogged(expired);
    }

    [UnitFact]
    public async Task GivenADeletionThatThrows_WhenTheJobRuns_ThenTheOthersGoOnAndItIsCountedAsAPurgeFailure()
    {
        // Arrange
        var expired = Expired(3);
        _finder.Items.AddRange(expired);
        _deleter.Throws.Add(expired[1].ItemId);

        // Act
        await Job().RunAsync(Token);

        // Assert
        Assert.Equal(3, _deleter.Requests.Count);
        var warnings = _logger.Entries.Where(entry => entry.Level == LogLevel.Warning).ToList();
        Assert.Contains(warnings, entry => entry.Message.Contains(nameof(InvalidOperationException), StringComparison.Ordinal));
        Assert.Equal(1, warnings[^1].GetProperty("Failed"));
        Assert.All(warnings, entry => Assert.Null(entry.Exception));
        lock (_measured)
        {
            Assert.Equal([("purge", "unavailable")], _measured);
        }

        NothingOfTheItemsWasLogged(expired);
    }

    [UnitFact]
    public async Task GivenItemsRestoredOrDeletedMeanwhile_WhenTheJobRuns_ThenTheyAreSkipped()
    {
        // Arrange: one restored after it was found (AF-01), one deleted by a device or another run first.
        var expired = Expired(3);
        _finder.Items.AddRange(expired);
        _deleter.Outcomes[expired[0].ItemId] = ItemDeletionOutcome.NotInTrash;
        _deleter.Outcomes[expired[2].ItemId] = ItemDeletionOutcome.NotFound;

        // Act
        await Job().RunAsync(Token);

        // Assert
        var summary = LogAssert.Single(_logger.Entries, LogLevel.Information);
        Assert.Equal(1, summary.GetProperty("Purged"));
        Assert.Equal(2, summary.GetProperty("Skipped"));
        Assert.Equal(0, summary.GetProperty("Failed"));
    }

    [UnitFact]
    public async Task GivenTheServerStopping_WhenTheJobRuns_ThenItStopsBetweenItemsSaysWhatItDidAndIsCancelled()
    {
        // Arrange
        var expired = Expired(5);
        _finder.Items.AddRange(expired);
        using var stopping = new CancellationTokenSource();
        _deleter.AfterEach = count =>
        {
            if (count == 2)
            {
                stopping.Cancel();
            }
        };

        // Act
        var run = Job().RunAsync(stopping.Token);

        // Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Equal(2, _deleter.Requests.Count);
        Assert.Equal(2, LogAssert.Single(_logger.Entries, LogLevel.Information).GetProperty("Purged"));
    }

    private sealed class ScopeMarker : IDisposable
    {
        public bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;
    }

    /// <summary>Answers the items after the key asked for, in key order, as the database does.</summary>
    private sealed class FakeFinder : IExpiredTrashFinder
    {
        public List<ExpiredItem> Items { get; } = [];

        public List<(DateTimeOffset Bound, long After, int Count)> Calls { get; } = [];

        public Task<IReadOnlyList<ExpiredItem>> FindAsync(DateTimeOffset trashedBefore, long after, int count,
            CancellationToken cancellationToken)
        {
            Calls.Add((trashedBefore, after, count));

            return Task.FromResult<IReadOnlyList<ExpiredItem>>(
                [.. Items.Where(item => item.Key > after).OrderBy(item => item.Key).Take(count)]);
        }
    }

    private sealed class RecordingDeleter
    {
        public Dictionary<Guid, ItemDeletionOutcome> Outcomes { get; } = [];

        public HashSet<Guid> Throws { get; } = [];

        public List<ItemDeletionRequest> Requests { get; } = [];

        public List<ScopeMarker> Scopes { get; } = [];

        public Action<int>? AfterEach { get; set; }

        public IItemDeleter In(ScopeMarker scope) => new Deleter(this, scope);

        private sealed class Deleter(RecordingDeleter recording, ScopeMarker scope) : IItemDeleter
        {
            public Task<ItemDeletion> DeleteAsync(ItemDeletionRequest request, CancellationToken cancellationToken)
            {
                recording.Requests.Add(request);
                recording.Scopes.Add(scope);
                recording.AfterEach?.Invoke(recording.Requests.Count);

                if (recording.Throws.Contains(request.ItemId))
                {
                    throw new InvalidOperationException($"The database failed under item {request.ItemId}.");
                }

                var outcome = recording.Outcomes.GetValueOrDefault(request.ItemId, ItemDeletionOutcome.Deleted);

                return Task.FromResult(new ItemDeletion(outcome, outcome == ItemDeletionOutcome.Deleted ? 7 : null));
            }
        }
    }
}
