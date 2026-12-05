using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Sync;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Domain.Tests.Sync;

public class ItemRevisionsTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
    private static readonly byte[] s_signature = [.. Enumerable.Repeat((byte)9, NewRevision.SignatureLength)];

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
        string storageKey = "items/a/b", Guid? itemId = null, DateTimeOffset? trashedAt = null) =>
        new(itemId ?? s_item, baseRevision, key, device, s_signature, storageKey, size, trashedAt);

    private static readonly Guid s_item = Guid.Parse("0b6f8c55-4a3e-4f0e-9a51-6f3c2b1d7e90");

    [UnitFact]
    public void GivenANewItem_WhenItsFirstRevisionIsStored_ThenItTakesTheAccountsNextNumberAndCountsItsSize()
    {
        // Arrange
        var (account, device, key) = Vault();

        // Act
        var stored = account.StoreRevision(null, Revision(device, key, null, 120), s_now);

        // Assert
        Assert.Equal(1, stored.Number);
        Assert.Null(stored.ReplacedStorageKey);
        Assert.Equal(2, account.NextRevision);
        Assert.Equal(120, account.StoredBytes);
        var item = stored.Item;
        Assert.Equal(s_item, item.PublicId);
        Assert.Same(account, item.Account);
        Assert.Same(key, item.ContentKey);
        Assert.Equal(1, item.CurrentRevision);
        Assert.Equal(120, item.Size);
        Assert.Equal(s_now, item.UpdatedAt);
        Assert.Null(item.TrashedAt);
        Assert.Equal(1, item.Revision.Number);
        Assert.Null(item.Revision.BaseRevision);
        Assert.Same(device, item.Revision.Device);
        Assert.Equal(s_signature, item.Revision.Signature);
        Assert.Equal("items/a/b", item.Revision.StorageKey);
        Assert.Contains(item, account.Items);
    }

    [UnitFact]
    public void GivenAnItem_WhenARevisionBasedOnItsCurrentOneIsStored_ThenItReplacesItAndTheStoredBytesFollow()
    {
        // Arrange
        var (account, device, key) = Vault();
        var first = account.StoreRevision(null, Revision(device, key, null, 100, "items/a/first"), s_now).Item;
        var later = s_now.AddMinutes(5);

        // Act
        var stored = account.StoreRevision(first,
            Revision(device, key, 1, 40, "items/a/second", trashedAt: later), later);

        // Assert
        Assert.Same(first, stored.Item);
        Assert.Equal(2, stored.Number);
        Assert.Equal("items/a/first", stored.ReplacedStorageKey);
        Assert.Equal(40, account.StoredBytes);
        Assert.Equal(3, account.NextRevision);
        Assert.Equal(2, first.CurrentRevision);
        Assert.Equal(later, first.TrashedAt);
        Assert.Equal(later, first.UpdatedAt);
        Assert.Equal(1, first.Revision.BaseRevision);
        Assert.Equal("items/a/second", first.Revision.StorageKey);
    }

    [UnitFact]
    public void GivenAnItem_WhenARevisionOnAStaleBaseIsStored_ThenItIsRefusedAndNothingChanges()
    {
        // Arrange
        var (account, device, key) = Vault();
        var item = account.StoreRevision(null, Revision(device, key, null, 100), s_now).Item;
        account.StoreRevision(item, Revision(device, key, 1, 100), s_now);

        // Act
        var storing = () => account.StoreRevision(item, Revision(device, key, 1, 5), s_now);

        // Assert
        Assert.Throws<InvalidOperationException>(storing);
        Assert.Equal(2, item.CurrentRevision);
        Assert.Equal(3, account.NextRevision);
    }

    [UnitTheory]
    [InlineData(null, null, true)]
    [InlineData(null, 1L, false)]
    [InlineData(1L, null, false)]
    [InlineData(1L, 1L, true)]
    [InlineData(2L, 1L, false)]
    public void GivenAnItemsCurrentRevision_WhenABaseIsChecked_ThenOnlyTheCurrentOneMatches(long? current,
        long? baseRevision, bool matches)
    {
        // Arrange
        var item = current is null ? null : new Item { CurrentRevision = current.Value };

        // Act
        var result = ItemRevisions.IsCurrentBase(item, baseRevision);

        // Assert
        Assert.Equal(matches, result);
    }

    [UnitTheory]
    [InlineData(null, 10L, true)]
    [InlineData(10L, 10L, true)]
    [InlineData(10L, 11L, false)]
    public void GivenAnItemLimit_WhenASizeIsChecked_ThenOnlyOneWithinItFits(long? itemBytes, long size, bool fits)
    {
        // Act
        var result = new StorageLimits(itemBytes, null).ItemFits(size);

        // Assert
        Assert.Equal(fits, result);
    }

    [UnitTheory]
    [InlineData(null, 100L, 0L, 1000L, true)]
    [InlineData(150L, 100L, 0L, 50L, true)]
    [InlineData(150L, 100L, 0L, 51L, false)]
    [InlineData(150L, 100L, 40L, 90L, true)]
    [InlineData(150L, 200L, 100L, 10L, true)]
    [InlineData(150L, 200L, 10L, 20L, false)]
    public void GivenAQuota_WhenARevisionReplacingAnotherIsChecked_ThenItFitsWhenTheTotalStaysWithinIt(
        long? quotaBytes, long storedBytes, long replacedSize, long size, bool fits)
    {
        // Act
        var result = new StorageLimits(null, quotaBytes).QuotaFits(storedBytes, replacedSize, size);

        // Assert
        Assert.Equal(fits, result);
    }
}
