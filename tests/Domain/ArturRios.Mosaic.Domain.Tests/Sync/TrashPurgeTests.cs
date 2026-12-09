using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Sync;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Domain.Tests.Sync;

public class TrashPurgeTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 7, 3, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan s_retention = TimeSpan.FromDays(30);

    private static Item Trashed(DateTimeOffset? trashedAt, DateTimeOffset? deletedAt = null) =>
        new() { PublicId = Guid.NewGuid(), TrashedAt = trashedAt, DeletedAt = deletedAt };

    private static bool Expired(Item item) =>
        TrashPurge.Expired(TrashPurge.Bound(s_now, s_retention)).Compile()(item);

    [UnitFact]
    public void GivenTheRetention_WhenTheBoundIsTaken_ThenItIsThatLongBeforeNow()
    {
        // Act
        var bound = TrashPurge.Bound(s_now, s_retention);

        // Assert
        Assert.Equal(new DateTimeOffset(2026, 11, 7, 3, 0, 0, TimeSpan.Zero), bound);
    }

    [UnitFact]
    public void GivenAnItemTrashedExactly30DaysAgo_WhenItIsChecked_ThenItIsNotExpiredYet()
    {
        // Arrange
        var item = Trashed(s_now.AddDays(-30));

        // Act
        var expired = Expired(item);

        // Assert
        Assert.False(expired);
        Assert.Equal(DeletionRefusal.NotInTrash, PermanentDeletion.Check(item, TrashPurge.Bound(s_now, s_retention)));
    }

    [UnitFact]
    public void GivenAnItemTrashed30DaysAndAMillisecondAgo_WhenItIsChecked_ThenItIsExpired()
    {
        // Arrange
        var item = Trashed(s_now.AddDays(-30).AddMilliseconds(-1));

        // Act
        var expired = Expired(item);

        // Assert
        Assert.True(expired);
        Assert.Equal(DeletionRefusal.None, PermanentDeletion.Check(item, TrashPurge.Bound(s_now, s_retention)));
    }

    [UnitTheory]
    [InlineData(14, false)]
    [InlineData(-3, false)]
    [InlineData(14, true)]
    [InlineData(-3, true)]
    public void GivenATrashTimeWithAnotherOffset_WhenItIsChecked_ThenOnlyTheInstantCounts(int offsetHours, bool older)
    {
        // Arrange: the same instants as the bound, and a millisecond before it, written in another time zone.
        var instant = TrashPurge.Bound(s_now, s_retention).AddMilliseconds(older ? -1 : 0);
        var item = Trashed(instant.ToOffset(TimeSpan.FromHours(offsetHours)));

        // Act
        var expired = Expired(item);

        // Assert
        Assert.Equal(older, expired);
    }

    [UnitFact]
    public void GivenAnItemOutOfTheTrashOrDeletedAlready_WhenItIsChecked_ThenItIsNotExpired()
    {
        // Arrange
        var live = Trashed(null);
        var deleted = Trashed(null, s_now.AddDays(-40));
        var inconsistent = Trashed(s_now.AddDays(-40), s_now.AddDays(-35));

        // Act & Assert
        Assert.False(Expired(live));
        Assert.False(Expired(deleted));
        Assert.False(Expired(inconsistent));
    }
}
