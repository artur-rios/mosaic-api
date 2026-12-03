namespace ArturRios.Mosaic.Domain.Scheduling;

/// <summary>
///     A time of day, in UTC, at which the server's daily jobs run (Operations &amp; Infrastructure Document,
///     IR-07).
/// </summary>
/// <param name="TimeOfDay">The time of day the jobs run at, in UTC.</param>
public sealed record DailySchedule(TimeOnly TimeOfDay)
{
    /// <summary>
    ///     The schedule the server runs on: 03:00 UTC, a quiet hour for the hosted service's users in both of
    ///     the regions it is priced for.
    /// </summary>
    public static DailySchedule Default { get; } = new(new TimeOnly(3, 0));

    /// <summary>
    ///     The first run strictly after <paramref name="now" />: today's, if its time has not come yet, and
    ///     tomorrow's otherwise. A run is never scheduled for the instant it was computed at, so a run that
    ///     finishes at once cannot be started twice.
    /// </summary>
    public DateTimeOffset NextRunAfter(DateTimeOffset now)
    {
        var utcNow = now.ToUniversalTime();
        var today = new DateTimeOffset(DateOnly.FromDateTime(utcNow.UtcDateTime).ToDateTime(TimeOfDay), TimeSpan.Zero);

        return today > utcNow ? today : today.AddDays(1);
    }
}
