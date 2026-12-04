using ArturRios.Mosaic.Domain.Scheduling;
using ArturRios.Mosaic.Shared.Jobs;
using ArturRios.Mosaic.Shared.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Infrastructure.Jobs;

/// <summary>
///     Runs every <see cref="IDailyJob" /> once a day, at <see cref="DailySchedule" />'s time, on the server's
///     clock (IR-07).
/// </summary>
/// <remarks>
///     <para>
///         The jobs run one after another, each in a dependency-injection scope of its own; a job that throws is
///         logged and counted, and the next one runs all the same. A day is never run twice, and a day the
///         server was down for is not caught up: every job must be written to catch up on its own next run,
///         which the four jobs' queries do by selecting everything that is due rather than what fell due
///         today.
///     </para>
///     <para>
///         With several instances each would run the jobs. The hosted service runs one; the jobs are written to
///         be safe to run twice regardless.
///     </para>
/// </remarks>
public sealed class DailyJobScheduler(
    IServiceScopeFactory scopes,
    DailySchedule schedule,
    TimeProvider clock,
    ILogger<DailyJobScheduler> logger) : BackgroundService
{
    /// <summary>When the jobs run next, once the scheduler is waiting for it; for the logs and the tests.</summary>
    public DateTimeOffset? NextRunAt { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Daily jobs run at {TimeOfDay} UTC", schedule.TimeOfDay);

        DateTimeOffset? last = null;

        while (!stoppingToken.IsCancellationRequested)
        {
            var next = NextRun(last);
            NextRunAt = next;

            try
            {
                await DelayUntilAsync(next, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }

            await RunAllAsync(stoppingToken);

            last = next;
        }
    }

    /// <summary>
    ///     The run after the last one, counted from when the last one was due rather than from when it finished,
    ///     so a slow run never pushes the next day's off; counted from now at start-up, or when the clock has
    ///     moved on by more than a day, so missed days are not run one after another.
    /// </summary>
    private DateTimeOffset NextRun(DateTimeOffset? last)
    {
        var now = clock.GetUtcNow();

        return schedule.NextRunAfter(last is { } previous && now - previous <= TimeSpan.FromDays(1) ? previous : now);
    }

    /// <summary>Runs every job once, now: what the schedule does each day.</summary>
    public async Task RunAllAsync(CancellationToken cancellationToken)
    {
        await using var listing = scopes.CreateAsyncScope();
        var names = listing.ServiceProvider.GetServices<IDailyJob>().Select(job => job.Name).ToList();

        for (var index = 0; index < names.Count; index++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            await using var scope = scopes.CreateAsyncScope();
            var job = scope.ServiceProvider.GetServices<IDailyJob>().ElementAt(index);

            try
            {
                await job.RunAsync(cancellationToken);

                MosaicMetrics.JobRun(job.Name, succeeded: true);
                logger.LogInformation("Daily job {Job} finished", job.Name);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                MosaicMetrics.JobRun(job.Name, succeeded: false);
                logger.LogError(exception, "Daily job {Job} failed", job.Name);
            }
        }
    }

    /// <summary>Waits until <paramref name="next" /> on the server's clock.</summary>
    private async Task DelayUntilAsync(DateTimeOffset next, CancellationToken cancellationToken)
    {
        var remaining = next - clock.GetUtcNow();

        if (remaining > TimeSpan.Zero)
        {
            await Task.Delay(remaining, clock, cancellationToken);
        }
    }
}
