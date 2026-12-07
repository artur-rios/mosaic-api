using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Sync;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Domain.Tests.Sync;

public class PermanentDeletionTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    private static readonly byte[] s_signature = [.. Enumerable.Repeat((byte)9, NewRevision.SignatureLength)];
    private static readonly Guid s_item = Guid.Parse("5a0e7c41-2b9d-4e3f-8c61-0d4f2e9b7a13");

    private static (Account Account, Device Device, ContentKey Key) Vault()
    {
        var account = Account.Open(Guid.NewGuid(), s_now);
        var key = Enumerable.Repeat((byte)7, DeviceRegistration.PublicKeyLength).ToArray();
        var device = account.SignInDevice(
            new DeviceRegistration("Laptop", DevicePlatform.Linux, DeviceClient.App, DeviceKind.Full, key, key),
            new RenewalGrant([1], s_now.AddDays(30)), s_now);
        var contentKey = new ContentKey
        {
            Id = 3,
            PublicId = Guid.NewGuid(),
            Account = account,
            Kind = ContentKeyKind.Personal,
            WrappedKey = [1]
        };

        return (account, device, contentKey);
    }

    private static NewRevision Revision(Device device, ContentKey key, long? baseRevision, long size,
        DateTimeOffset? trashedAt, string storageKey = "items/a/b") =>
        new(s_item, baseRevision, key, device, s_signature, storageKey, size, trashedAt);

    /// <summary>An item of 100 bytes, put in the Trash by its second revision, beside another of 30 bytes.</summary>
    private static (Account Account, Device Device, ContentKey Key, Item Item) Trashed()
    {
        var (account, device, key) = Vault();
        var item = account.StoreRevision(null, Revision(device, key, null, 100, null, "items/a/first"), s_now).Item;
        account.StoreRevision(item, Revision(device, key, 1, 100, s_now.AddDays(-2), "items/a/trashed"), s_now);
        account.StoreRevision(null,
            new NewRevision(Guid.NewGuid(), null, key, device, s_signature, "items/a/other", 30, null), s_now);

        return (account, device, key, item);
    }

    [UnitFact]
    public void GivenAnItemInTheTrash_WhenItIsDeletedPermanently_ThenItTakesTheNextNumberAsATombstoneAndItsBytesAreFreed()
    {
        // Arrange
        var (account, _, _, item) = Trashed();
        var later = s_now.AddHours(1);

        // Act
        var deleted = account.DeleteItem(item, later);

        // Assert
        Assert.Same(item, deleted.Item);
        Assert.Equal(4, deleted.Number);
        Assert.Equal("items/a/trashed", deleted.StorageKey);
        Assert.Equal(5, account.NextRevision);
        Assert.Equal(30, account.StoredBytes);
        // What stays is a tombstone: the item's identifier and the number devices learn of its deletion by.
        Assert.Equal(s_item, item.PublicId);
        Assert.Equal(4, item.CurrentRevision);
        Assert.Equal(later, item.DeletedAt);
        Assert.Equal(later, item.UpdatedAt);
        Assert.Equal(0, item.Size);
        Assert.Null(item.TrashedAt);
        Assert.Null(item.Revision);
        Assert.Contains(item, account.Items);
    }

    [UnitFact]
    public void GivenAnItemOutOfTheTrash_WhenItIsDeletedPermanently_ThenItIsRefusedAndNothingChanges()
    {
        // Arrange
        var (account, device, key) = Vault();
        var item = account.StoreRevision(null, Revision(device, key, null, 100, null), s_now).Item;

        // Act
        var deleting = () => account.DeleteItem(item, s_now);

        // Assert
        Assert.Throws<InvalidOperationException>(deleting);
        Assert.Equal(1, item.CurrentRevision);
        Assert.Null(item.DeletedAt);
        Assert.NotNull(item.Revision);
        Assert.Equal(2, account.NextRevision);
        Assert.Equal(100, account.StoredBytes);
    }

    [UnitFact]
    public void GivenADeletedItem_WhenItIsDeletedAgain_ThenItIsRefusedAndKeepsItsNumber()
    {
        // Arrange
        var (account, _, _, item) = Trashed();
        account.DeleteItem(item, s_now);

        // Act
        var deleting = () => account.DeleteItem(item, s_now.AddMinutes(1));

        // Assert
        Assert.Throws<InvalidOperationException>(deleting);
        Assert.Equal(4, item.CurrentRevision);
        Assert.Equal(5, account.NextRevision);
    }

    [UnitFact]
    public void GivenADeletedItem_WhenARevisionIsStoredOverIt_ThenItIsRefusedAndItStaysDeleted()
    {
        // Arrange
        var (account, device, key, item) = Trashed();
        account.DeleteItem(item, s_now);

        // Act
        var storing = () => account.StoreRevision(item, Revision(device, key, 4, 10, null), s_now);

        // Assert
        Assert.Throws<InvalidOperationException>(storing);
        Assert.NotNull(item.DeletedAt);
        Assert.Equal(4, item.CurrentRevision);
        Assert.Equal(30, account.StoredBytes);
    }

    [UnitFact]
    public void GivenNoItemOrADeletedOne_WhenADeletionIsChecked_ThenThereIsNoSuchItem()
    {
        // Arrange
        var deleted = new Item { TrashedAt = null, DeletedAt = s_now };

        // Act
        var none = PermanentDeletion.Check(null);
        var gone = PermanentDeletion.Check(deleted);

        // Assert
        Assert.Equal(DeletionRefusal.NotFound, none);
        Assert.Equal(DeletionRefusal.NotFound, gone);
    }

    [UnitTheory]
    [InlineData(null, null, DeletionRefusal.NotInTrash)]
    [InlineData(-3, null, DeletionRefusal.None)]
    [InlineData(-31, -30, DeletionRefusal.None)]
    [InlineData(-30, -30, DeletionRefusal.NotInTrash)]
    [InlineData(-29, -30, DeletionRefusal.NotInTrash)]
    [InlineData(null, -30, DeletionRefusal.NotInTrash)]
    public void GivenAnItem_WhenADeletionIsChecked_ThenOnlyOneInTheTrashSinceBeforeTheBoundMayGo(int? trashedDaysAgo,
        int? boundDaysAgo, DeletionRefusal expected)
    {
        // Arrange
        var item = new Item { TrashedAt = trashedDaysAgo is { } days ? s_now.AddDays(days) : null };
        DateTimeOffset? before = boundDaysAgo is { } bound ? s_now.AddDays(bound) : null;

        // Act
        var refusal = PermanentDeletion.Check(item, before);

        // Assert
        Assert.Equal(expected, refusal);
    }
}
