using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Scheduling;
using ArturRios.Mosaic.Infrastructure.Jobs;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Jobs;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ArturRios.Mosaic.Infrastructure.Tests.Jobs;

public sealed class DailyJobSchedulerTests : IAsyncDisposable
{
    private static readonly DateTimeOffset s_start = new(2026, 12, 3, 2, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan s_wait = TimeSpan.FromSeconds(10);

    private readonly CountingClock _clock = new(s_start);
    private int _timersSeen;
    private readonly RunLog _runs = new();
    private readonly ServiceProvider _services;
    private readonly DailyJobScheduler _scheduler;

    public DailyJobSchedulerTests()
    {
        var services = new ServiceCollection();
        services.AddSingleton(_runs);
        services.AddScoped<ScopeMarker>();
        services.AddScoped<IDailyJob>(provider => new RecordingJob("first", provider, _runs));
        services.AddScoped<IDailyJob>(provider => new RecordingJob("failing", provider, _runs, fails: true));
        services.AddScoped<IDailyJob>(provider => new RecordingJob("last", provider, _runs));
        _services = services.BuildServiceProvider();

        _scheduler = new DailyJobScheduler(_services.GetRequiredService<IServiceScopeFactory>(),
            DailySchedule.Default, _clock, NullLogger<DailyJobScheduler>.Instance);
    }

    public async ValueTask DisposeAsync()
    {
        await _scheduler.StopAsync(CancellationToken.None);
        _scheduler.Dispose();
        await _services.DisposeAsync();
    }

    private void AdvanceTo(DateTimeOffset target) => _clock.Advance(target - _clock.GetUtcNow());

    /// <summary>A fake clock that counts the timers made on it, so a test knows when the scheduler is waiting.</summary>
    private sealed class CountingClock(DateTimeOffset start) : FakeTimeProvider(start)
    {
        private int _timers;

        public int TimersCreated => Volatile.Read(ref _timers);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            Interlocked.Increment(ref _timers);

            return timer;
        }
    }

    /// <summary>
    ///     Waits until the scheduler, which starts on a thread of its own, is waiting for <paramref name="run" />:
    ///     it names the run and has set a new timer for it.
    /// </summary>
    private async Task WaitUntilWaitingForAsync(DateTimeOffset run)
    {
        var deadline = DateTime.UtcNow + s_wait;

        while (_scheduler.NextRunAt != run || _clock.TimersCreated <= _timersSeen)
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"The scheduler is waiting for {_scheduler.NextRunAt}, not {run}.");
            }

            await Task.Delay(10);
        }

        _timersSeen = _clock.TimersCreated;
    }

    [UnitFact]
    public async Task GivenTheServerStartsBeforeTheRunTime_WhenTheClockReachesIt_ThenEveryJobRunsOnceInOrder()
    {
        // Arrange
        await _scheduler.StartAsync(TestContext.Current.CancellationToken);
        await WaitUntilWaitingForAsync(new DateTimeOffset(2026, 12, 3, 3, 0, 0, TimeSpan.Zero));

        // Act
        AdvanceTo(new DateTimeOffset(2026, 12, 3, 2, 59, 0, TimeSpan.Zero));
        var before = _runs.Names.ToList();
        AdvanceTo(new DateTimeOffset(2026, 12, 3, 3, 0, 0, TimeSpan.Zero));
        await _runs.WaitForAsync(3, s_wait);

        // Assert
        Assert.Empty(before);
        Assert.Equal(["first", "failing", "last"], _runs.Names);
    }

    [UnitFact]
    public async Task GivenADayHasRun_WhenTheNextDayComes_ThenTheJobsRunAgain()
    {
        // Arrange
        await _scheduler.StartAsync(TestContext.Current.CancellationToken);
        await WaitUntilWaitingForAsync(new DateTimeOffset(2026, 12, 3, 3, 0, 0, TimeSpan.Zero));
        AdvanceTo(new DateTimeOffset(2026, 12, 3, 3, 0, 0, TimeSpan.Zero));
        await _runs.WaitForAsync(3, s_wait);
        await WaitUntilWaitingForAsync(new DateTimeOffset(2026, 12, 4, 3, 0, 0, TimeSpan.Zero));

        // Act
        AdvanceTo(new DateTimeOffset(2026, 12, 4, 3, 0, 0, TimeSpan.Zero));
        await _runs.WaitForAsync(6, s_wait);

        // Assert
        Assert.Equal(6, _runs.Names.Count);
    }

    [UnitFact]
    public async Task GivenAJobThatFails_WhenTheJobsRun_ThenTheOthersStillRun()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;

        // Act
        await _scheduler.RunAllAsync(token);

        // Assert
        Assert.Equal(["first", "failing", "last"], _runs.Names);
    }

    [UnitFact]
    public async Task GivenSeveralJobs_WhenTheyRun_ThenEachRunsInAScopeOfItsOwn()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;

        // Act
        await _scheduler.RunAllAsync(token);

        // Assert
        Assert.Equal(3, _runs.Scopes.Distinct().Count());
    }

    [UnitFact]
    public async Task GivenACancelledRun_WhenTheJobsRun_ThenNoneRuns()
    {
        // Arrange
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        // Act
        await _scheduler.RunAllAsync(cancelled.Token);

        // Assert
        Assert.Empty(_runs.Names);
    }

    [UnitFact]
    public async Task GivenTheServerStops_WhenTheSchedulerIsWaiting_ThenItStopsWithoutRunning()
    {
        // Arrange
        await _scheduler.StartAsync(TestContext.Current.CancellationToken);
        await WaitUntilWaitingForAsync(new DateTimeOffset(2026, 12, 3, 3, 0, 0, TimeSpan.Zero));

        // Act
        await _scheduler.StopAsync(TestContext.Current.CancellationToken);
        AdvanceTo(new DateTimeOffset(2026, 12, 3, 4, 0, 0, TimeSpan.Zero));

        // Assert
        Assert.True(_scheduler.ExecuteTask!.IsCompletedSuccessfully);
        Assert.Empty(_runs.Names);
    }

    [UnitFact]
    public void GivenTheFiveDailyJobs_WhenNamed_ThenEachHasADistinctName()
    {
        // Arrange
        IDailyJob[] jobs =
        [
            new TrashPurgeJob(_services.GetRequiredService<IServiceScopeFactory>(), TrashSettings.Default, _clock,
                NullLogger<TrashPurgeJob>.Instance),
            new SubscriptionEndJob(_services.GetRequiredService<IServiceScopeFactory>(), _clock,
                NullLogger<SubscriptionEndJob>.Instance),
            new ScheduledChangeJob(_services.GetRequiredService<IServiceScopeFactory>(), _clock,
                NullLogger<ScheduledChangeJob>.Instance),
            new DowngradeWarningJob(new AsyncFakeRepository<Subscription, long>(), Mock.Of<ILiveConnections>(),
                SubscriptionSettings.Default, _clock, NullLogger<DowngradeWarningJob>.Instance),
            new EndedVaultDeletionJob(_services.GetRequiredService<IServiceScopeFactory>(), _clock,
                NullLogger<EndedVaultDeletionJob>.Instance)
        ];

        // Act
        var names = jobs.Select(job => job.Name).ToList();

        // Assert
        Assert.Equal(["trash-purge", "subscription-end", "scheduled-change", "downgrade-warning", "ended-vault-deletion"],
            names);
    }

    private sealed class ScopeMarker;

    private sealed class RunLog
    {
        private readonly Lock _gate = new();
        private readonly List<string> _names = [];
        private readonly List<object> _scopes = [];

        public IReadOnlyList<string> Names
        {
            get
            {
                lock (_gate)
                {
                    return [.. _names];
                }
            }
        }

        public IReadOnlyList<object> Scopes
        {
            get
            {
                lock (_gate)
                {
                    return [.. _scopes];
                }
            }
        }

        public void Add(string name, object scope)
        {
            lock (_gate)
            {
                _names.Add(name);
                _scopes.Add(scope);
            }
        }

        public async Task WaitForAsync(int count, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;

            while (Names.Count < count)
            {
                if (DateTime.UtcNow > deadline)
                {
                    throw new TimeoutException($"Expected {count} runs, saw {Names.Count}.");
                }

                await Task.Delay(10);
            }
        }
    }

    private sealed class RecordingJob(string name, IServiceProvider scope, RunLog runs, bool fails = false) : IDailyJob
    {
        public string Name => name;

        public Task RunAsync(CancellationToken cancellationToken)
        {
            runs.Add(name, scope.GetRequiredService<ScopeMarker>());

            return fails ? throw new InvalidOperationException("The job failed.") : Task.CompletedTask;
        }
    }
}
