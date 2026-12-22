using ArturRios.Mosaic.Domain.Scheduling;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Domain.Tests.Scheduling;

public class DailyScheduleTests
{
    private static readonly DailySchedule s_schedule = new(new TimeOnly(3, 0));

    [UnitFact]
    public void GivenATimeBeforeTheRunTime_WhenTheNextRunIsComputed_ThenItIsTodays()
    {
        // Arrange
        var now = new DateTimeOffset(2026, 12, 3, 2, 59, 59, TimeSpan.Zero);

        // Act
        var next = s_schedule.NextRunAfter(now);

        // Assert
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 3, 0, 0, TimeSpan.Zero), next);
    }

    [UnitFact]
    public void GivenExactlyTheRunTime_WhenTheNextRunIsComputed_ThenItIsTomorrows()
    {
        // Arrange
        var now = new DateTimeOffset(2026, 12, 3, 3, 0, 0, TimeSpan.Zero);

        // Act
        var next = s_schedule.NextRunAfter(now);

        // Assert
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 3, 0, 0, TimeSpan.Zero), next);
    }

    [UnitFact]
    public void GivenATimeAfterTheRunTime_WhenTheNextRunIsComputed_ThenItIsTomorrows()
    {
        // Arrange
        var now = new DateTimeOffset(2026, 12, 31, 18, 0, 0, TimeSpan.Zero);

        // Act
        var next = s_schedule.NextRunAfter(now);

        // Assert
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 3, 0, 0, TimeSpan.Zero), next);
    }

    [UnitFact]
    public void GivenATimeWithAnOffset_WhenTheNextRunIsComputed_ThenTheRunTimeIsInUtc()
    {
        // Arrange: 23:30 in UTC-03:00 is 02:30 UTC the next day.
        var now = new DateTimeOffset(2026, 12, 3, 23, 30, 0, TimeSpan.FromHours(-3));

        // Act
        var next = s_schedule.NextRunAfter(now);

        // Assert
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 3, 0, 0, TimeSpan.Zero), next);
        Assert.Equal(TimeSpan.Zero, next.Offset);
    }

    [UnitFact]
    public void GivenTheDefaultSchedule_WhenItIsRead_ThenItRunsAtThreeUtc()
    {
        // Arrange
        var schedule = DailySchedule.Default;

        // Act
        var timeOfDay = schedule.TimeOfDay;

        // Assert
        Assert.Equal(new TimeOnly(3, 0), timeOfDay);
    }
}
