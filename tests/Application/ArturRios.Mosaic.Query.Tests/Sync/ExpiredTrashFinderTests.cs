using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Sync;
using ArturRios.Mosaic.Query.Sync;
using ArturRios.Mosaic.Query.Tests.Handlers;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Query.Tests.Sync;

public class ExpiredTrashFinderTests
{
    private static readonly DateTimeOffset s_bound = SyncVault.Now.AddDays(-30);

    private readonly SyncVault _vault = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ExpiredTrashFinder Finder() => new(_vault.Items);

    private Item Trashed(DateTimeOffset? trashedAt) => _vault.Store(Guid.NewGuid(), trashedAt: trashedAt);

    /// <summary>An item of another account, stored in the same table, in the Trash since <paramref name="trashedAt" />.</summary>
    private Item OfAnotherAccount(DateTimeOffset trashedAt)
    {
        var account = Account.Open(Guid.NewGuid(), SyncVault.Now.AddDays(-90));
        account.Id = 77;
        var key = Enumerable.Repeat((byte)5, DeviceRegistration.PublicKeyLength).ToArray();
        var device = account.SignInDevice(
            new DeviceRegistration("Phone", DevicePlatform.Android, DeviceClient.App, DeviceKind.Full, key, key),
            new RenewalGrant([7], SyncVault.Now.AddDays(30)), SyncVault.Now);
        var contentKey = new ContentKey
        {
            Id = 70,
            PublicId = Guid.NewGuid(),
            Account = account,
            Kind = ContentKeyKind.Personal,
            WrappedKey = [1]
        };
        var item = account.StoreRevision(null,
            new NewRevision(Guid.NewGuid(), null, contentKey, device, [.. Enumerable.Repeat((byte)4, NewRevision.SignatureLength)],
                $"items/{account.PublicId:N}/{Guid.NewGuid():N}", 10, trashedAt), SyncVault.Now).Item;
        _vault.Items.CreateAsync(item, Token).GetAwaiter().GetResult();

        return item;
    }

    [UnitFact]
    public async Task GivenItemsAroundTheBound_WhenTheExpiredOnesAreFound_ThenOnlyThoseTrashedBeforeItAre()
    {
        // Arrange
        var exactly = Trashed(s_bound);
        var justBefore = Trashed(s_bound.AddMilliseconds(-1));
        var otherZone = Trashed(s_bound.AddMilliseconds(-1).ToOffset(TimeSpan.FromHours(-5)));
        var sameInstantOtherZone = Trashed(s_bound.ToOffset(TimeSpan.FromHours(9)));
        var fresh = Trashed(SyncVault.Now.AddDays(-2));
        var live = Trashed(null);

        // Act
        var found = await Finder().FindAsync(s_bound, 0, 100, Token);

        // Assert
        Assert.Equal([justBefore.PublicId, otherZone.PublicId], found.Select(item => item.ItemId));
        Assert.DoesNotContain(found, item => item.ItemId == exactly.PublicId || item.ItemId == sameInstantOtherZone.PublicId
                                              || item.ItemId == fresh.PublicId || item.ItemId == live.PublicId);
    }

    [UnitFact]
    public async Task GivenExpiredItemsOfTwoAccounts_WhenFound_ThenEachNamesItsAccountAndItsKeyInKeyOrder()
    {
        // Arrange
        var mine = Trashed(SyncVault.Now.AddDays(-45));
        var theirs = OfAnotherAccount(SyncVault.Now.AddDays(-31));

        // Act
        var found = await Finder().FindAsync(s_bound, 0, 100, Token);

        // Assert
        Assert.Equal(
            [new ExpiredItem(mine.Id, _vault.Account.PublicId, mine.PublicId), new ExpiredItem(theirs.Id, theirs.Account.PublicId, theirs.PublicId)],
            found);
    }

    [UnitFact]
    public async Task GivenAnItemDeletedPermanentlyAlready_WhenFound_ThenItIsNot()
    {
        // Arrange
        var deleted = _vault.Delete(Guid.NewGuid());

        // Act
        var found = await Finder().FindAsync(SyncVault.Now.AddDays(1), 0, 100, Token);

        // Assert
        Assert.NotNull(deleted.DeletedAt);
        Assert.Empty(found);
    }

    [UnitFact]
    public async Task GivenManyExpiredItems_WhenABatchIsAskedAfterAKey_ThenItHoldsAtMostThatManyAfterIt()
    {
        // Arrange
        var expired = Enumerable.Range(0, 5).Select(_ => Trashed(SyncVault.Now.AddDays(-40))).ToList();

        // Act
        var first = await Finder().FindAsync(s_bound, 0, 2, Token);
        var next = await Finder().FindAsync(s_bound, first[^1].Key, 2, Token);
        var last = await Finder().FindAsync(s_bound, next[^1].Key, 2, Token);

        // Assert
        Assert.Equal(expired.Select(item => item.PublicId), first.Concat(next).Concat(last).Select(item => item.ItemId));
        Assert.Single(last);
    }
}
