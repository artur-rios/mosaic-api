namespace ArturRios.Mosaic.Shared.Jobs;

/// <summary>
///     A job the server runs once a day (Operations &amp; Infrastructure Document, IR-07). Each run happens in a
///     dependency-injection scope of its own, and a job that fails does not keep the others from running.
/// </summary>
public interface IDailyJob
{
    /// <summary>The job's name, as the log shows it.</summary>
    string Name { get; }

    /// <summary>Runs the job once. It must be safe to run again after a failure or a missed day.</summary>
    Task RunAsync(CancellationToken cancellationToken);
}
