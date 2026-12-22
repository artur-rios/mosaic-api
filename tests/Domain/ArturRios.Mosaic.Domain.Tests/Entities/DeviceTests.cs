using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Domain.Tests.Entities;

public class DeviceTests
{
    private static readonly DateTimeOffset s_signedInAt = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset s_now = s_signedInAt.AddDays(2);

    private static Device SignedIn(Account account, DeviceKind kind = DeviceKind.Full)
    {
        var key = Enumerable.Repeat((byte)7, DeviceRegistration.PublicKeyLength).ToArray();
        var client = kind == DeviceKind.Agent ? DeviceClient.Cli : DeviceClient.App;
        var registration = new DeviceRegistration("Laptop", DevicePlatform.Linux, client, kind, key, key);

        return account.SignInDevice(registration, new RenewalGrant([1, 2, 3], s_signedInAt.AddDays(30)), s_signedInAt);
    }

    private static ContentKey ProjectKey(Account account, long id) => new()
    {
        Id = id,
        PublicId = Guid.NewGuid(),
        Account = account,
        AccountId = account.Id,
        Kind = ContentKeyKind.Project
    };

    private static void Grant(Device device, ContentKey key) => device.KeyGrants.Add(new DeviceKeyGrant
    {
        Device = device,
        Kind = DeviceKeyGrantKind.ContentKey,
        ContentKeyId = key.Id,
        ContentKey = key,
        SealedKey = [4, 4, 4]
    });

    [UnitFact]
    public void GivenAFullDeviceOfAnAccountWithAVault_WhenRemoved_ThenItsSessionEndsItsGrantsGoAndTheVaultKeyIsDue()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_signedInAt);
        var device = SignedIn(account);
        device.KeyGrants.Add(new DeviceKeyGrant { Device = device, Kind = DeviceKeyGrantKind.VaultKey, SealedKey = [1] });

        // Act
        var removed = device.Remove(s_now, vaultExists: true);

        // Assert
        Assert.True(removed);
        Assert.Equal(s_now, device.Session.EndedAt);
        Assert.Empty(device.KeyGrants);
        var due = Assert.Single(account.PendingKeyReplacements);
        Assert.True(due.IsVaultKey);
        Assert.Equal(s_now, due.DueSince);
        Assert.Same(account, due.Account);
    }

    [UnitFact]
    public void GivenAFullDeviceOfAnAccountWithoutAVault_WhenRemoved_ThenItsSessionEndsAndNoKeyIsDue()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_signedInAt);
        var device = SignedIn(account);

        // Act
        var removed = device.Remove(s_now, vaultExists: false);

        // Assert
        Assert.True(removed);
        Assert.NotNull(device.Session.EndedAt);
        Assert.Empty(account.PendingKeyReplacements);
    }

    [UnitFact]
    public void GivenAnAgentDevice_WhenRemoved_ThenEachOfItsProjectsKeysIsDueAndTheVaultKeyIsNot()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_signedInAt);
        var agent = SignedIn(account, DeviceKind.Agent);
        var first = ProjectKey(account, 11);
        var second = ProjectKey(account, 12);
        Grant(agent, first);
        Grant(agent, second);

        // Act
        agent.Remove(s_now, vaultExists: true);

        // Assert
        Assert.Empty(agent.KeyGrants);
        Assert.Equal([11L, 12L], account.PendingKeyReplacements.Select(x => x.ContentKeyId ?? 0).Order());
        Assert.All(account.PendingKeyReplacements, due => Assert.False(due.IsVaultKey));
        Assert.Equal([first, second], account.PendingKeyReplacements.Select(x => x.ContentKey).OrderBy(x => x!.Id));
    }

    [UnitFact]
    public void GivenKeysAlreadyDue_WhenAnotherDeviceThatHeldThemIsRemoved_ThenNoneIsRecordedTwiceAndTheFirstDateStays()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_signedInAt);
        var key = ProjectKey(account, 21);
        var firstAgent = SignedIn(account, DeviceKind.Agent);
        var secondAgent = SignedIn(account, DeviceKind.Agent);
        Grant(firstAgent, key);
        Grant(secondAgent, key);
        firstAgent.Remove(s_now, vaultExists: true);
        var firstFull = SignedIn(account);
        var secondFull = SignedIn(account);
        firstFull.Remove(s_now, vaultExists: true);

        // Act
        secondAgent.Remove(s_now.AddHours(1), vaultExists: true);
        secondFull.Remove(s_now.AddHours(1), vaultExists: true);

        // Assert
        Assert.Equal(2, account.PendingKeyReplacements.Count);
        Assert.Single(account.PendingKeyReplacements, x => x.IsVaultKey);
        Assert.Single(account.PendingKeyReplacements, x => x.ContentKeyId == 21);
        Assert.All(account.PendingKeyReplacements, due => Assert.Equal(s_now, due.DueSince));
    }

    [UnitFact]
    public void GivenADeviceWhoseSessionHadEnded_WhenRemoved_ThenNothingChangesAndItSaysSo()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_signedInAt);
        var device = SignedIn(account);
        device.Session.End(s_signedInAt.AddDays(1));

        // Act
        var removed = device.Remove(s_now, vaultExists: true);

        // Assert
        Assert.False(removed);
        Assert.Equal(s_signedInAt.AddDays(1), device.Session.EndedAt);
        Assert.Empty(account.PendingKeyReplacements);
        Assert.Null(device.RemovedAtRevision);
    }

    [UnitFact]
    public void GivenAnAccountThatStoredRevisions_WhenADeviceIsRemoved_ThenItRecordsTheLastRevisionNumberTaken()
    {
        // Arrange: revisions 1 to 7 are taken; the next one would be 8.
        var account = Account.Open(Guid.NewGuid(), s_signedInAt);
        var device = SignedIn(account);
        account.NextRevision = 8;

        // Act
        device.Remove(s_now, vaultExists: true);

        // Assert
        Assert.Equal(7, device.RemovedAtRevision);
        Assert.Equal(8, account.NextRevision);
    }

    [UnitFact]
    public void GivenAnAccountThatStoredNoRevision_WhenADeviceIsRemoved_ThenItRecordsRevisionZero()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_signedInAt);
        var device = SignedIn(account);

        // Act
        device.Remove(s_now, vaultExists: false);

        // Assert
        Assert.Equal(0, device.RemovedAtRevision);
    }

    [UnitFact]
    public void GivenASignedInDevice_WhenNotRemoved_ThenItHasNoRemovalRevision()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_signedInAt);

        // Act
        var device = SignedIn(account);

        // Assert
        Assert.Null(device.RemovedAtRevision);
    }

    [UnitFact]
    public void GivenAFullDeviceAndTheKeysTheVaultKeeps_WhenRemoved_ThenTheVaultKeyAndEachKeptKeyAreDue()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_signedInAt);
        var device = SignedIn(account);
        var kept = ProjectKey(account, 21);
        var retired = ProjectKey(account, 22);
        retired.ReplacedAt = s_signedInAt;
        retired.Retire(s_signedInAt);
        account.PendingKeyReplacements.Add(new PendingKeyReplacement
        {
            Account = account,
            ContentKey = kept,
            ContentKeyId = kept.Id,
            DueSince = s_signedInAt
        });
        var personal = ProjectKey(account, 23);

        // Act
        device.Remove(s_now, vaultExists: true, liveKeys: [kept, retired, personal]);

        // Assert
        Assert.Single(account.PendingKeyReplacements, x => x.IsVaultKey);
        Assert.Equal([21L, 23L], account.PendingKeyReplacements.Where(x => !x.IsVaultKey).Select(x => x.ContentKeyId ?? 0).Order());
        Assert.Equal(s_signedInAt, account.PendingKeyReplacements.Single(x => x.ContentKeyId == 21).DueSince);
        Assert.Equal(s_now, account.PendingKeyReplacements.Single(x => x.ContentKeyId == 23).DueSince);
    }

    [UnitFact]
    public void GivenAKeyWithoutASuccessor_WhenRetired_ThenItIsRefusedAndKept()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_signedInAt);
        var key = ProjectKey(account, 31);
        key.WrappedKey = [1, 2, 3];

        // Act
        var refused = Assert.Throws<InvalidOperationException>(() => key.Retire(s_now));

        // Assert
        Assert.NotNull(refused);
        Assert.True(key.IsCurrent);
        Assert.Equal([1, 2, 3], key.WrappedKey);
    }

    [UnitFact]
    public void GivenAReplacedKey_WhenRetired_ThenItIsNoLongerKeptAndItsWrappedBytesAreGone()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_signedInAt);
        var key = ProjectKey(account, 32);
        key.WrappedKey = [1, 2, 3];
        key.ReplacedAt = s_signedInAt;

        // Act
        key.Retire(s_now);

        // Assert
        Assert.False(key.IsLive);
        Assert.False(key.IsCurrent);
        Assert.Equal(s_now, key.RetiredAt);
        Assert.Empty(key.WrappedKey);
    }
}
