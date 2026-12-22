using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Sync;
using ArturRios.Mosaic.Query.Handlers;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.Time.Testing;

namespace ArturRios.Mosaic.Query.Tests.Handlers;

public class GetDevicesQueryHandlerTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private readonly AsyncFakeRepository<Device, long> _devices = new();
    private readonly AsyncFakeRepository<PendingKeyReplacement, long> _pending = new();
    private readonly AsyncFakeRepository<Item, long> _items = new();
    private readonly AsyncFakeRepository<FormerDevice, long> _former = new();
    private readonly AsyncFakeRepository<KeyReplacementClaim, long> _claims = new();
    private readonly FakeTimeProvider _clock = new(s_now);
    private long _nextDeviceId = 1;

    private GetDevicesQueryHandler Handler() => new(_devices, _pending, _items, _former, _claims, _clock);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static byte[] Key(byte fill) => [.. Enumerable.Repeat(fill, DeviceRegistration.PublicKeyLength)];

    private async Task<Device> DeviceAsync(Account account, string name, DateTimeOffset signedInAt,
        DeviceKind kind = DeviceKind.Full, DevicePlatform platform = DevicePlatform.Linux)
    {
        var client = kind == DeviceKind.Agent ? DeviceClient.Cli : DeviceClient.App;
        var device = account.SignInDevice(new DeviceRegistration(name, platform, client, kind, Key(1), Key(2)),
            new RenewalGrant([3], signedInAt.AddDays(30)), signedInAt);
        device.LastActiveAt = signedInAt.AddHours(1);
        device.Id = _nextDeviceId++;
        await _devices.CreateAsync(device, Token);

        return device;
    }

    private static ContentKey ProjectKey(Account account, Guid id) =>
        new() { PublicId = id, Account = account, AccountId = account.Id, Kind = ContentKeyKind.Project };

    private static void Grant(Device device, ContentKey key) => device.KeyGrants.Add(new DeviceKeyGrant
    {
        Device = device,
        Kind = DeviceKeyGrantKind.ContentKey,
        ContentKey = key,
        SealedKey = [1]
    });

    private static GetDevicesQuery Query(Device caller) => new()
    {
        AccountId = caller.Account.PublicId,
        DeviceId = caller.PublicId,
        DeviceKind = caller.Kind
    };

    [UnitFact]
    public async Task GivenAnAccountsDevices_WhenAFullDeviceListsThem_ThenEachComesWithItsDetailsAndTheCallerIsMarked()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-9));
        var phone = await DeviceAsync(account, "Phone", s_now.AddDays(-2), platform: DevicePlatform.Android);
        var laptop = await DeviceAsync(account, "Laptop", s_now.AddDays(-5));

        // Act
        var output = await Handler().HandleAsync(Query(phone), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([DeviceMessages.DevicesRead], output.Messages);
        var devices = output.Data!.Devices;
        Assert.Equal([laptop.PublicId, phone.PublicId], devices.Select(x => x.Id));
        Assert.Equal(["Laptop", "Phone"], devices.Select(x => x.Name));
        Assert.Equal(["Linux", "Android"], devices.Select(x => x.Platform));
        Assert.Equal(["App", "App"], devices.Select(x => x.Client));
        Assert.Equal(["Full", "Full"], devices.Select(x => x.Kind));
        Assert.Equal([false, true], devices.Select(x => x.Current));
        Assert.Equal([s_now.AddDays(-5), s_now.AddDays(-2)], devices.Select(x => x.SignedInAt));
        Assert.Equal([s_now.AddDays(-5).AddHours(1), s_now.AddDays(-2).AddHours(1)], devices.Select(x => x.LastActiveAt));
        Assert.All(devices, device => Assert.Null(device.Projects));
        Assert.Equal(Convert.ToBase64String(Key(1)), devices[0].EncryptionPublicKey);
        Assert.Equal(Convert.ToBase64String(Key(2)), devices[0].SigningPublicKey);
        Assert.NotNull(output.Data.KeyReplacement);
        Assert.False(output.Data.KeyReplacement.Due);
    }

    [UnitFact]
    public async Task GivenDevicesWhoseSessionsEnded_WhenTheDevicesAreListed_ThenTheyAreOffTheList()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-9));
        var caller = await DeviceAsync(account, "Laptop", s_now.AddDays(-5));
        var removed = await DeviceAsync(account, "Old phone", s_now.AddDays(-4));
        removed.Session.End(s_now.AddDays(-1));
        var expired = await DeviceAsync(account, "Unused tablet", s_now.AddDays(-60));
        expired.Session.RenewalExpiresAt = s_now.AddDays(-30);

        // Act
        var output = await Handler().HandleAsync(Query(caller), Token);

        // Assert: a device whose renewal token expired unused may still hold keys, so it stays to be removed.
        Assert.Equal(["Unused tablet", "Laptop"], output.Data!.Devices.Select(x => x.Name));
    }

    [UnitFact]
    public async Task GivenAnotherAccountsDevices_WhenTheDevicesAreListed_ThenNoneOfThemIsListed()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-9));
        var caller = await DeviceAsync(account, "Laptop", s_now.AddDays(-5));
        var stranger = Account.Open(Guid.NewGuid(), s_now.AddDays(-9));
        await DeviceAsync(stranger, "Someone else's phone", s_now.AddDays(-3));

        // Act
        var output = await Handler().HandleAsync(Query(caller), Token);

        // Assert
        Assert.Equal([caller.PublicId], output.Data!.Devices.Select(x => x.Id));
    }

    [UnitFact]
    public async Task GivenAnAgentDevice_WhenAFullDeviceListsTheDevices_ThenItSeesTheAgentsProjectsSorted()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-9));
        var caller = await DeviceAsync(account, "Laptop", s_now.AddDays(-5));
        var agent = await DeviceAsync(account, "Claude", s_now.AddDays(-1), DeviceKind.Agent);
        var second = Guid.Parse("b2222222-0000-4000-8000-000000000000");
        var first = Guid.Parse("a1111111-0000-4000-8000-000000000000");
        Grant(agent, ProjectKey(account, second));
        Grant(agent, ProjectKey(account, first));

        // Act
        var output = await Handler().HandleAsync(Query(caller), Token);

        // Assert
        var listed = Assert.Single(output.Data!.Devices, x => x.Id == agent.PublicId);
        Assert.Equal("Agent", listed.Kind);
        Assert.Equal("Cli", listed.Client);
        Assert.Equal([first, second], listed.Projects);
    }

    [UnitFact]
    public async Task GivenAnAgentDevice_WhenItListsTheDevices_ThenItSeesOnlyItsOwnProjectsAndNoKeyReplacement()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-9));
        await DeviceAsync(account, "Laptop", s_now.AddDays(-5));
        var caller = await DeviceAsync(account, "Claude", s_now.AddDays(-2), DeviceKind.Agent);
        var other = await DeviceAsync(account, "Codex", s_now.AddDays(-1), DeviceKind.Agent);
        var own = Guid.NewGuid();
        Grant(caller, ProjectKey(account, own));
        Grant(other, ProjectKey(account, Guid.NewGuid()));
        account.PendingKeyReplacements.Add(new PendingKeyReplacement { Account = account, DueSince = s_now });
        await _pending.CreateAsync(account.PendingKeyReplacements[0], Token);

        // Act
        var output = await Handler().HandleAsync(Query(caller), Token);

        // Assert
        Assert.True(output.Success);
        Assert.Equal([own], output.Data!.Devices.Single(x => x.Id == caller.PublicId).Projects);
        Assert.Null(output.Data.Devices.Single(x => x.Id == other.PublicId).Projects);
        Assert.Null(output.Data.KeyReplacement);
    }

    [UnitFact]
    public async Task GivenKeysOfRemovedDevicesDue_WhenAFullDeviceListsTheDevices_ThenItLearnsWhichAreDue()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-9));
        var caller = await DeviceAsync(account, "Laptop", s_now.AddDays(-5));
        var keyId = Guid.NewGuid();
        await _pending.CreateAsync(new PendingKeyReplacement
        {
            Account = account,
            ContentKey = ProjectKey(account, keyId),
            ContentKeyId = 5,
            DueSince = s_now
        }, Token);
        var stranger = Account.Open(Guid.NewGuid(), s_now.AddDays(-9));
        await _pending.CreateAsync(new PendingKeyReplacement { Account = stranger, DueSince = s_now }, Token);

        // Act
        var output = await Handler().HandleAsync(Query(caller), Token);

        // Assert
        var due = output.Data!.KeyReplacement!;
        Assert.True(due.Due);
        Assert.False(due.VaultKey);
        Assert.Equal([keyId], due.ContentKeyIds);
    }

    [UnitFact]
    public async Task GivenTheKeysOfARemovedFullDeviceAndOneReplacedAlready_WhenTheDevicesAreListed_ThenEachKeyIsDueOrRetiring()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-9));
        var caller = await DeviceAsync(account, "Laptop", s_now.AddDays(-5));
        var due = ProjectKey(account, Guid.NewGuid());
        var replaced = ProjectKey(account, Guid.NewGuid());
        replaced.ReplacedAt = s_now;
        var retired = ProjectKey(account, Guid.NewGuid());
        retired.ReplacedAt = s_now;
        retired.Retire(s_now);
        await _pending.CreateAsync(new PendingKeyReplacement { Account = account, DueSince = s_now }, Token);
        foreach (var key in new[] { due, replaced, retired })
        {
            await _pending.CreateAsync(new PendingKeyReplacement { Account = account, ContentKey = key, DueSince = s_now },
                Token);
        }

        // Act
        var output = await Handler().HandleAsync(Query(caller), Token);

        // Assert
        var replacement = output.Data!.KeyReplacement!;
        Assert.True(replacement.VaultKey);
        Assert.Equal([due.PublicId], replacement.ContentKeyIds);
        Assert.Equal([replaced.PublicId], replacement.RetiringKeyIds);
        Assert.Null(replacement.Claim);
    }

    [UnitTheory]
    [InlineData(1, true)]
    [InlineData(3, false)]
    public async Task GivenAFullDeviceReplacingTheKeys_WhenTheDevicesAreListed_ThenItsClaimShowsWhileItLasts(
        int minutesLater, bool shown)
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-9));
        var caller = await DeviceAsync(account, "Laptop", s_now.AddDays(-5));
        var replacing = await DeviceAsync(account, "Desktop", s_now.AddDays(-4));
        var claim = new KeyReplacementClaim { Account = account, AccountId = account.Id };
        claim.GiveTo(replacing, s_now);
        await _claims.CreateAsync(claim, Token);
        _clock.Advance(TimeSpan.FromMinutes(minutesLater));

        // Act
        var output = await Handler().HandleAsync(Query(caller), Token);

        // Assert
        var held = output.Data!.KeyReplacement!.Claim;
        Assert.Equal(shown, held is not null);
        if (shown)
        {
            Assert.Equal(replacing.PublicId, held!.DeviceId);
            Assert.Equal("Desktop", held.DeviceName);
            Assert.Equal(s_now + KeyReplacementClaim.Lifetime, held.ExpiresAt);
        }
    }

    /// <summary>Stores a revision of a new item signed by <paramref name="device" />, as an upload would.</summary>
    private async Task<long> StoreAsync(Account account, Device device)
    {
        var key = ProjectKey(account, Guid.NewGuid());
        var stored = account.StoreRevision(null,
            new NewRevision(Guid.NewGuid(), null, key, device,
                [.. Enumerable.Repeat((byte)4, NewRevision.SignatureLength)], "items/x", 10, null), s_now);
        await _items.CreateAsync(stored.Item, Token);

        return stored.Number;
    }

    [UnitFact]
    public async Task GivenARemovedDeviceThatSignedRevisions_WhenTheDevicesAreListed_ThenItIsARemovedSignerUpToItsRemoval()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-9));
        var caller = await DeviceAsync(account, "Laptop", s_now.AddDays(-5));
        var removed = await DeviceAsync(account, "Old phone", s_now.AddDays(-4), platform: DevicePlatform.Android);
        await StoreAsync(account, removed);
        await StoreAsync(account, caller);
        removed.Remove(s_now, vaultExists: true);
        await StoreAsync(account, caller);

        // Act
        var output = await Handler().HandleAsync(Query(caller), Token);

        // Assert: it is off the device list, and its signing key comes with the last revision taken before its removal.
        Assert.DoesNotContain(output.Data!.Devices, x => x.Id == removed.PublicId);
        var signer = Assert.Single(output.Data.RemovedSigners);
        Assert.Equal(removed.PublicId, signer.Id);
        Assert.Equal("Full", signer.Kind);
        Assert.Equal(Convert.ToBase64String(Key(2)), signer.SigningPublicKey);
        Assert.Equal(2, signer.RemovedAtRevision);
    }

    [UnitFact]
    public async Task GivenARemovedSignersItemDeletedPermanently_WhenTheDevicesAreListed_ThenItsTombstoneBoundsNothing()
    {
        // Arrange: the deletion is a number of the account's sequence that no device signed.
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-9));
        var caller = await DeviceAsync(account, "Laptop", s_now.AddDays(-5));
        var signedOut = await DeviceAsync(account, "Tablet", s_now.AddDays(-4));
        var last = await StoreAsync(account, signedOut);
        var trashed = account.StoreRevision(null,
            new NewRevision(Guid.NewGuid(), null, ProjectKey(account, Guid.NewGuid()), caller,
                [.. Enumerable.Repeat((byte)4, NewRevision.SignatureLength)], "items/y", 10, s_now), s_now);
        await _items.CreateAsync(trashed.Item, Token);
        account.DeleteItem(trashed.Item, s_now);
        signedOut.Session.End(s_now);

        // Act
        var output = await Handler().HandleAsync(Query(caller), Token);

        // Assert
        Assert.Equal(last, Assert.Single(output.Data!.RemovedSigners).RemovedAtRevision);
    }

    [UnitFact]
    public async Task GivenADeviceSignedOutAfterUploading_WhenTheDevicesAreListed_ThenItIsARemovedSignerUpToItsLastRevision()
    {
        // Arrange: a session ended otherwise than by a removal records no number, so the last revision it signed bounds it.
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-9));
        var caller = await DeviceAsync(account, "Laptop", s_now.AddDays(-5));
        var signedOut = await DeviceAsync(account, "Tablet", s_now.AddDays(-4));
        await StoreAsync(account, signedOut);
        var last = await StoreAsync(account, signedOut);
        await StoreAsync(account, caller);
        signedOut.Session.End(s_now);

        // Act
        var output = await Handler().HandleAsync(Query(caller), Token);

        // Assert
        var signer = Assert.Single(output.Data!.RemovedSigners);
        Assert.Equal(signedOut.PublicId, signer.Id);
        Assert.Equal(last, signer.RemovedAtRevision);
    }

    [UnitFact]
    public async Task GivenEndedDevicesThatSignNoCurrentRevision_WhenTheDevicesAreListed_ThenNoneIsARemovedSigner()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-9));
        var caller = await DeviceAsync(account, "Laptop", s_now.AddDays(-5));
        var removed = await DeviceAsync(account, "Old phone", s_now.AddDays(-4));
        removed.Remove(s_now, vaultExists: true);
        var stranger = Account.Open(Guid.NewGuid(), s_now.AddDays(-9));
        var strangers = await DeviceAsync(stranger, "Someone else's phone", s_now.AddDays(-3));
        await StoreAsync(stranger, strangers);
        strangers.Remove(s_now, vaultExists: true);

        // Act
        var output = await Handler().HandleAsync(Query(caller), Token);

        // Assert
        Assert.Empty(output.Data!.RemovedSigners);
    }

    [UnitFact]
    public async Task GivenARemovedAgentDevice_WhenAnAgentDeviceListsTheDevices_ThenItSeesTheRemovedSignerToo()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-9));
        await DeviceAsync(account, "Laptop", s_now.AddDays(-5));
        var caller = await DeviceAsync(account, "Claude", s_now.AddDays(-2), DeviceKind.Agent);
        var removed = await DeviceAsync(account, "Codex", s_now.AddDays(-1), DeviceKind.Agent);
        var number = await StoreAsync(account, removed);
        removed.Remove(s_now, vaultExists: true);

        // Act
        var output = await Handler().HandleAsync(Query(caller), Token);

        // Assert
        var signer = Assert.Single(output.Data!.RemovedSigners);
        Assert.Equal(removed.PublicId, signer.Id);
        Assert.Equal("Agent", signer.Kind);
        Assert.Equal(number, signer.RemovedAtRevision);
    }

    [UnitFact]
    public async Task GivenAVaultMovedHereWithFormerDevices_WhenADeviceListsTheDevices_ThenTheAccountsFormerDevicesComeWithTheirKeys()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-9));
        account.Id = 5;
        var other = Account.Open(Guid.NewGuid(), s_now.AddDays(-9));
        other.Id = 6;
        var agent = await DeviceAsync(account, "Agent", s_now.AddDays(-1), DeviceKind.Agent);
        var laptop = Guid.Parse("00000000-0000-4000-8000-000000000002");
        var removed = Guid.Parse("00000000-0000-4000-8000-000000000001");
        await _former.CreateAsync(new FormerDevice
        {
            Account = account,
            AccountId = account.Id,
            PublicId = laptop,
            Kind = DeviceKind.Full,
            Name = "Laptop",
            SigningPublicKey = Key(8)
        }, Token);
        await _former.CreateAsync(new FormerDevice
        {
            Account = account,
            AccountId = account.Id,
            PublicId = removed,
            Kind = DeviceKind.Agent,
            SigningPublicKey = Key(9)
        }, Token);
        await _former.CreateAsync(new FormerDevice
        {
            Account = other,
            AccountId = other.Id,
            PublicId = Guid.NewGuid(),
            Kind = DeviceKind.Full,
            SigningPublicKey = Key(7)
        }, Token);

        // Act
        var output = await Handler().HandleAsync(Query(agent), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        var former = output.Data!.FormerDevices;
        Assert.Equal([removed, laptop], former.Select(x => x.Id));
        Assert.Equal(["Agent", "Full"], former.Select(x => x.Kind));
        Assert.Equal([null, "Laptop"], former.Select(x => x.Name));
        Assert.Equal([Convert.ToBase64String(Key(9)), Convert.ToBase64String(Key(8))],
            former.Select(x => x.SigningPublicKey));
    }
}
