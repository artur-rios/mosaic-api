using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Sync;
using ArturRios.Util.Test.Mock;

namespace ArturRios.Mosaic.Query.Tests.Handlers;

/// <summary>An account with a personal and a project key, a laptop, and items stored the way uploads store them.</summary>
public sealed class SyncVault
{
    public static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    public SyncVault()
    {
        Account = Account.Open(Guid.NewGuid(), Now.AddDays(-1));
        Accounts.CreateAsync(Account).GetAwaiter().GetResult();
        Personal = Key(ContentKeyKind.Personal);
        Project = Key(ContentKeyKind.Project);
        Laptop = Device(DeviceKind.Full);
    }

    public AsyncFakeRepository<Account, long> Accounts { get; } = new();
    public AsyncFakeRepository<Item, long> Items { get; } = new();
    public AsyncFakeRepository<DeviceKeyGrant, long> Grants { get; } = new();
    public Account Account { get; }
    public ContentKey Personal { get; }
    public ContentKey Project { get; }
    public Device Laptop { get; }

    private ContentKey Key(ContentKeyKind kind) => new()
    {
        Id = (long)kind + 10,
        PublicId = Guid.NewGuid(),
        Account = Account,
        AccountId = Account.Id,
        Kind = kind,
        WrappedKey = [1]
    };

    public Device Device(DeviceKind kind, params ContentKey[] projects)
    {
        var key = Enumerable.Repeat((byte)5, DeviceRegistration.PublicKeyLength).ToArray();
        var client = kind == DeviceKind.Agent ? DeviceClient.Cli : DeviceClient.App;
        var device = Account.SignInDevice(new DeviceRegistration("Device", DevicePlatform.Linux, client, kind, key, key),
            new RenewalGrant([7], Now.AddDays(30)), Now);
        device.Id = Account.Devices.Count + 100;

        foreach (var project in projects)
        {
            var grant = new DeviceKeyGrant
            {
                Device = device,
                DeviceId = device.Id,
                Kind = DeviceKeyGrantKind.ContentKey,
                ContentKey = project,
                ContentKeyId = project.Id,
                SealedKey = [2]
            };
            Grants.CreateAsync(grant).GetAwaiter().GetResult();
        }

        return device;
    }

    /// <summary>Stores a revision of <paramref name="itemId" /> on its current one, as an upload would.</summary>
    public Item Store(Guid itemId, ContentKey? key = null, long size = 10, DateTimeOffset? trashedAt = null,
        Device? device = null)
    {
        var current = Items.Query().SingleOrDefault(x => x.PublicId == itemId);
        var stored = Account.StoreRevision(current,
            new NewRevision(itemId, current?.CurrentRevision, key ?? Personal, device ?? Laptop,
                [.. Enumerable.Repeat((byte)4, NewRevision.SignatureLength)], $"items/{Account.PublicId:N}/{Guid.NewGuid():N}",
                size, trashedAt), Now);

        if (current is null)
        {
            Items.CreateAsync(stored.Item).GetAwaiter().GetResult();
        }

        return stored.Item;
    }

    /// <summary>Deletes <paramref name="itemId" /> permanently, in the Trash first, as a deletion would (UC-52).</summary>
    public Item Delete(Guid itemId)
    {
        var item = Store(itemId, trashedAt: Now.AddDays(-1));
        Account.DeleteItem(item, Now);

        return item;
    }
}
