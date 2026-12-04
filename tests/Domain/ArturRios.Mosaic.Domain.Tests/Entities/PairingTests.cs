using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Pairings;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Domain.Tests.Entities;

public class PairingTests
{
    private const long AccountId = 7;
    private const long CreatorId = 3;

    private static readonly DateTimeOffset s_now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan s_lifetime = TimeSpan.FromMinutes(10);
    private static readonly byte[] s_key = [.. Enumerable.Repeat((byte)9, DeviceRegistration.PublicKeyLength)];

    private static ContentKey ProjectKey(long id, ContentKeyKind kind = ContentKeyKind.Project, long accountId = AccountId,
        DateTimeOffset? retiredAt = null) => new()
        {
            Id = id,
            PublicId = Guid.NewGuid(),
            AccountId = accountId,
            Kind = kind,
            WrappedKey = [1],
            RetiredAt = retiredAt
        };

    private static Pairing Full() =>
        Pairing.Open(AccountId, CreatorId, DeviceKind.Full, [], [1], [2], s_now, s_lifetime);

    private static Pairing Agent(params ContentKey[] keys) =>
        Pairing.Open(AccountId, CreatorId, DeviceKind.Agent, keys, [1], [2], s_now, s_lifetime);

    private static DeviceRegistration Requester(DeviceClient client = DeviceClient.Cli, string? name = "Build box") =>
        new(name, DevicePlatform.Linux, client, DeviceKind.Full, s_key, s_key);

    private static SealedKey Sealed(Guid? contentKeyId, int length = 120) =>
        new(contentKeyId, [.. Enumerable.Repeat((byte)5, length)]);

    private static Pairing Requested(Pairing pairing)
    {
        pairing.Request(Requester(), [4], s_now.AddMinutes(1));

        return pairing;
    }

    [UnitFact]
    public void GivenAFullDevicesPairing_WhenOpened_ThenItIsOpenUntilItsLifetimeEndsAndHandsOverTheVaultKey()
    {
        // Act
        var pairing = Full();

        // Assert
        Assert.NotEqual(Guid.Empty, pairing.PublicId);
        Assert.Equal(PairingStatus.Open, pairing.Status);
        Assert.Equal(s_now + s_lifetime, pairing.ExpiresAt);
        Assert.Equal(DeviceKind.Full, pairing.DeviceKind);
        var key = Assert.Single(pairing.Keys);
        Assert.Equal(DeviceKeyGrantKind.VaultKey, key.Kind);
        Assert.Null(key.ContentKeyId);
        Assert.Null(key.SealedKey);
    }

    [UnitFact]
    public void GivenAnAgentDevicesProjects_WhenOpened_ThenItHandsOverEachProjectsContentKey()
    {
        // Arrange
        var first = ProjectKey(11);
        var second = ProjectKey(12);

        // Act
        var pairing = Agent(first, second);

        // Assert
        Assert.Equal(DeviceKind.Agent, pairing.DeviceKind);
        Assert.Equal([first.PublicId, second.PublicId], pairing.Keys.Select(key => key.ContentKeyPublicId!.Value));
        Assert.All(pairing.Keys, key => Assert.Equal(DeviceKeyGrantKind.ContentKey, key.Kind));
        Assert.Equal([11L, 12L], pairing.Keys.Select(key => key.ContentKeyId!.Value));
    }

    [UnitFact]
    public void GivenAnAgentDeviceWithoutProjects_WhenOpened_ThenItIsRefused()
    {
        // Act and Assert
        Assert.Throws<ArgumentException>(() => Agent());
    }

    [UnitFact]
    public void GivenTheVaultsPersonalKey_WhenAnAgentDeviceIsOpenedWithIt_ThenItIsRefused()
    {
        // Act and Assert
        Assert.Throws<ArgumentException>(() => Agent(ProjectKey(11, ContentKeyKind.Personal)));
    }

    [UnitFact]
    public void GivenAnotherAccountsOrARetiredOrTheSameKeyTwice_WhenAnAgentDeviceIsOpened_ThenItIsRefused()
    {
        // Arrange
        var key = ProjectKey(11);

        // Act and Assert
        Assert.Throws<ArgumentException>(() => Agent(ProjectKey(12, accountId: AccountId + 1)));
        Assert.Throws<ArgumentException>(() => Agent(ProjectKey(12, retiredAt: s_now)));
        Assert.Throws<ArgumentException>(() => Agent(key, key));
    }

    [UnitFact]
    public void GivenAFullDeviceWithProjects_WhenOpened_ThenItIsRefused()
    {
        // Act and Assert
        Assert.Throws<ArgumentException>(() =>
            Pairing.Open(AccountId, CreatorId, DeviceKind.Full, [ProjectKey(11)], [1], [2], s_now, s_lifetime));
    }

    [UnitFact]
    public void GivenAnOpenPairing_WhenItsLifetimeEnds_ThenItIsExpiredAndFinished()
    {
        // Arrange
        var pairing = Full();

        // Act
        var before = pairing.StatusAt(s_now + s_lifetime - TimeSpan.FromSeconds(1));
        var after = pairing.StatusAt(s_now + s_lifetime);

        // Assert
        Assert.Equal(PairingStatus.Open, before);
        Assert.Equal(PairingStatus.Expired, after);
        Assert.True(pairing.IsFinishedAt(s_now + s_lifetime));
        Assert.False(pairing.IsFinishedAt(s_now));
    }

    [UnitFact]
    public void GivenAnOpenPairing_WhenANewDeviceRequestsIt_ThenItIsRequestedWithTheDevicesNameKeysAndClaimTokenHash()
    {
        // Arrange
        var pairing = Full();

        // Act
        pairing.Request(Requester(DeviceClient.App, "  Phone  "), [4, 4], s_now.AddMinutes(1));

        // Assert
        Assert.Equal(PairingStatus.Requested, pairing.Status);
        Assert.Equal("Phone", pairing.RequesterDeviceName);
        Assert.Equal(DevicePlatform.Linux, pairing.RequesterPlatform);
        Assert.Equal(DeviceClient.App, pairing.RequesterClient);
        Assert.Equal(s_key, pairing.RequesterEncryptionPublicKey);
        Assert.Equal(s_key, pairing.RequesterSigningPublicKey);
        Assert.Equal([4, 4], pairing.ClaimTokenHash);
    }

    [UnitFact]
    public void GivenARequestedOrExpiredPairing_WhenRequestedAgain_ThenItIsRefused()
    {
        // Arrange
        var requested = Requested(Full());
        var expired = Full();

        // Act and Assert
        Assert.Throws<InvalidOperationException>(() => requested.Request(Requester(), [5], s_now.AddMinutes(2)));
        Assert.Throws<InvalidOperationException>(() => expired.Request(Requester(), [5], s_now + s_lifetime));
    }

    [UnitFact]
    public void GivenAnAgentPairing_WhenAnAppRequestsIt_ThenItIsRefused()
    {
        // Arrange
        var pairing = Agent(ProjectKey(11));

        // Act and Assert
        Assert.Throws<ArgumentException>(() => pairing.Request(Requester(DeviceClient.App), [4], s_now));
        Assert.Equal(PairingStatus.Open, pairing.Status);
    }

    [UnitFact]
    public void GivenARequesterWithAShortKeyOrALongName_WhenItRequests_ThenItIsRefused()
    {
        // Arrange
        var pairing = Full();
        var shortKey = new DeviceRegistration("Phone", DevicePlatform.Android, DeviceClient.App, DeviceKind.Full, [1],
            s_key);
        var longName = Requester(name: new string('a', DeviceRegistration.MaximumNameLength + 1));

        // Act and Assert
        Assert.Throws<ArgumentException>(() => pairing.Request(shortKey, [4], s_now));
        Assert.Throws<ArgumentException>(() => pairing.Request(longName, [4], s_now));
    }

    [UnitFact]
    public void GivenARequestedFullPairing_WhenApprovedWithTheSealedVaultKey_ThenItIsApprovedAndHoldsIt()
    {
        // Arrange
        var pairing = Requested(Full());
        var sealedKey = Sealed(null);

        // Act
        pairing.Approve([sealedKey], s_now.AddMinutes(2));

        // Assert
        Assert.Equal(PairingStatus.Approved, pairing.Status);
        Assert.Equal(sealedKey.Sealed, Assert.Single(pairing.Keys).SealedKey);
    }

    [UnitFact]
    public void GivenARequestedAgentPairing_WhenApprovedWithEachProjectsSealedKey_ThenEachKeyHoldsItsOwn()
    {
        // Arrange
        var first = ProjectKey(11);
        var second = ProjectKey(12);
        var pairing = Requested(Agent(first, second));

        // Act
        pairing.Approve([Sealed(second.PublicId, 100), Sealed(first.PublicId, 90)], s_now.AddMinutes(2));

        // Assert
        Assert.Equal(90, pairing.Keys.Single(key => key.ContentKeyId == 11).SealedKey!.Length);
        Assert.Equal(100, pairing.Keys.Single(key => key.ContentKeyId == 12).SealedKey!.Length);
    }

    [UnitFact]
    public void GivenSealedKeysThatAreNotThePairings_WhenApproved_ThenItIsRefused()
    {
        // Arrange
        var project = ProjectKey(11);
        var full = Requested(Full());
        var agent = Requested(Agent(project));

        // Act and Assert
        Assert.Throws<ArgumentException>(() => full.Approve([], s_now));
        Assert.Throws<ArgumentException>(() => full.Approve([Sealed(project.PublicId)], s_now));
        Assert.Throws<ArgumentException>(() => full.Approve([Sealed(null), Sealed(null)], s_now));
        Assert.Throws<ArgumentException>(() => full.Approve([Sealed(null, SealedKey.MinimumLength - 1)], s_now));
        Assert.Throws<ArgumentException>(() => agent.Approve([Sealed(null)], s_now));
        Assert.Throws<ArgumentException>(() => agent.Approve([Sealed(Guid.NewGuid())], s_now));
        Assert.Equal(PairingStatus.Requested, full.Status);
    }

    [UnitFact]
    public void GivenAnOpenOrExpiredPairing_WhenApproved_ThenItIsRefused()
    {
        // Arrange
        var open = Full();
        var expired = Requested(Full());

        // Act and Assert
        Assert.Throws<InvalidOperationException>(() => open.Approve([Sealed(null)], s_now));
        Assert.Throws<InvalidOperationException>(() => expired.Approve([Sealed(null)], s_now + s_lifetime));
    }

    [UnitFact]
    public void GivenAnOpenOrRequestedPairing_WhenDeclined_ThenItIsDeclinedAndFinished()
    {
        // Arrange
        var open = Full();
        var requested = Requested(Full());

        // Act
        open.Decline(s_now);
        requested.Decline(s_now);

        // Assert
        Assert.Equal(PairingStatus.Declined, open.Status);
        Assert.Equal(PairingStatus.Declined, requested.StatusAt(s_now + s_lifetime));
        Assert.True(requested.IsFinishedAt(s_now));
    }

    [UnitFact]
    public void GivenAnApprovedOrDeclinedPairing_WhenDeclined_ThenItIsRefused()
    {
        // Arrange
        var approved = Requested(Full());
        approved.Approve([Sealed(null)], s_now);
        var declined = Full();
        declined.Decline(s_now);

        // Act and Assert
        Assert.Throws<InvalidOperationException>(() => approved.Decline(s_now));
        Assert.Throws<InvalidOperationException>(() => declined.Decline(s_now));
    }

    [UnitFact]
    public void GivenAnApprovedAgentPairing_WhenClaimed_ThenTheDeviceIsAnAgentWithItsProjectsKeysAndAFreshSession()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_now);
        account.Id = AccountId;
        var project = ProjectKey(11);
        var pairing = Requested(Agent(project));
        var sealedKey = Sealed(project.PublicId);
        pairing.Approve([sealedKey], s_now);

        // Act
        var device = pairing.Claim(account, new RenewalGrant([8], s_now.AddDays(30)), s_now.AddMinutes(3));

        // Assert
        Assert.Equal(PairingStatus.Claimed, pairing.Status);
        Assert.Null(pairing.ClaimTokenHash);
        Assert.All(pairing.Keys, key => Assert.Null(key.SealedKey));
        Assert.Equal(DeviceKind.Agent, device.Kind);
        Assert.Equal(DeviceClient.Cli, device.Client);
        Assert.Equal("Build box", device.Name);
        Assert.Equal(s_key, device.EncryptionPublicKey);
        Assert.Contains(device, account.Devices);
        Assert.Equal([8], device.Session.RenewalTokenHash);
        var grant = Assert.Single(device.KeyGrants);
        Assert.Equal(DeviceKeyGrantKind.ContentKey, grant.Kind);
        Assert.Equal(11, grant.ContentKeyId);
        Assert.Equal(sealedKey.Sealed, grant.SealedKey);
    }

    [UnitFact]
    public void GivenARequestedPairingOrAnotherAccount_WhenClaimed_ThenItIsRefused()
    {
        // Arrange
        var account = Account.Open(Guid.NewGuid(), s_now);
        account.Id = AccountId;
        var other = Account.Open(Guid.NewGuid(), s_now);
        other.Id = AccountId + 1;
        var requested = Requested(Full());
        var approved = Requested(Full());
        approved.Approve([Sealed(null)], s_now);
        var grant = new RenewalGrant([8], s_now.AddDays(30));

        // Act and Assert
        Assert.Throws<InvalidOperationException>(() => requested.Claim(account, grant, s_now));
        Assert.Throws<ArgumentException>(() => approved.Claim(other, grant, s_now));
        Assert.Throws<InvalidOperationException>(() => approved.Claim(account, grant, s_now + s_lifetime));
        Assert.Empty(account.Devices);
    }
}
