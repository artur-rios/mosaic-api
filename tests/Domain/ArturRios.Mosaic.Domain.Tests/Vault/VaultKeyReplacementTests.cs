using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Vault;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Domain.Tests.Vault;

public class VaultKeyReplacementTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    private readonly Account _account = Account.Open(Guid.NewGuid(), s_now);
    private readonly ContentKey _personal;
    private readonly ContentKey _project;
    private readonly ContentKey _later;
    private readonly Device _full;
    private readonly Device _agent;

    public VaultKeyReplacementTests()
    {
        _personal = Key(1, ContentKeyKind.Personal);
        _project = Key(2, ContentKeyKind.Project);
        _later = Key(3, ContentKeyKind.Project);
        _full = SignedIn(DeviceKind.Full);
        _agent = SignedIn(DeviceKind.Agent);
        _agent.KeyGrants.Add(new DeviceKeyGrant
        {
            Device = _agent,
            Kind = DeviceKeyGrantKind.ContentKey,
            ContentKey = _project,
            ContentKeyId = _project.Id
        });
    }

    private static WrappedVaultKey Envelope() => new(Bytes(73), Bytes(16), 3, 256L * 1024 * 1024);

    private static byte[] Bytes(int length) => [.. Enumerable.Repeat((byte)5, length)];

    private ContentKey Key(long id, ContentKeyKind kind) => new()
    {
        Id = id,
        PublicId = Guid.NewGuid(),
        Account = _account,
        AccountId = _account.Id,
        Kind = kind,
        WrappedKey = Bytes(73)
    };

    private Device SignedIn(DeviceKind kind)
    {
        var key = Bytes(DeviceRegistration.PublicKeyLength);
        var client = kind == DeviceKind.Agent ? DeviceClient.Cli : DeviceClient.App;

        return _account.SignInDevice(new DeviceRegistration("Laptop", DevicePlatform.Linux, client, kind, key, key),
            new RenewalGrant([1], s_now.AddDays(30)), s_now);
    }

    private List<PendingKeyReplacement> Due(params ContentKey[] keys) =>
    [
        new() { Account = _account },
        .. keys.Select(key => new PendingKeyReplacement { Account = _account, ContentKey = key, ContentKeyId = key.Id })
    ];

    private static ReplacementKey Rewrap(ContentKey key) =>
        new(new WrappedContentKey(key.PublicId, Bytes(73), key.Kind), null);

    private static ReplacementKey Successor(ContentKey key, Guid? id = null, ContentKeyKind? kind = null) =>
        new(new WrappedContentKey(id ?? Guid.NewGuid(), Bytes(73), kind ?? key.Kind), key.PublicId);

    private static VaultKeyReplacement Replacement(IEnumerable<ReplacementKey> keys, params KeySeal[] seals) =>
        new(Envelope(), Envelope(), 1, [.. keys], seals);

    private KeySeal ToFull => new(_full.PublicId, null, Bytes(120));

    private List<ContentKey> Keys => [_personal, _project, _later];

    [UnitFact]
    public void GivenTheKeysAFullDeviceHeld_WhenEveryKeptKeyIsRewrappedAndEachDueOneHasASuccessor_ThenNothingRefusesIt()
    {
        // Arrange
        var personal = Successor(_personal);
        var project = Successor(_project);
        var replacement = Replacement([Rewrap(_personal), Rewrap(_project), Rewrap(_later), personal, project],
            new KeySeal(_full.PublicId, null, Bytes(120)), new KeySeal(_agent.PublicId, project.Key.PublicId, Bytes(120)));

        // Act
        var refusal = replacement.Check(Keys, Due(_personal, _project), [_full, _agent]);

        // Assert
        Assert.True(replacement.IsWithinBounds);
        Assert.Equal(KeyReplacementRefusal.None, refusal);
        Assert.Equal(3, replacement.Rewrapped.Count());
        Assert.Equal(2, replacement.Successors.Count());
    }

    [UnitFact]
    public void GivenAKeyMadeMeanwhile_WhenTheReplacementDoesNotWrapItAgain_ThenTheKeysChanged()
    {
        // Arrange
        var replacement = Replacement([Rewrap(_personal), Rewrap(_project), Successor(_personal), Successor(_project)]);

        // Act
        var refusal = replacement.Check(Keys, Due(_personal, _project), []);

        // Assert
        Assert.Equal(KeyReplacementRefusal.KeysChanged, refusal);
    }

    [UnitFact]
    public void GivenAKeyDue_WhenTheReplacementGivesItNoSuccessor_ThenTheKeysChanged()
    {
        // Arrange
        var replacement = Replacement([Rewrap(_personal), Rewrap(_project), Rewrap(_later), Successor(_personal)]);

        // Act
        var refusal = replacement.Check(Keys, Due(_personal, _project), []);

        // Assert
        Assert.Equal(KeyReplacementRefusal.KeysChanged, refusal);
    }

    [UnitFact]
    public void GivenAKeyNotDue_WhenTheReplacementGivesItASuccessor_ThenTheKeyIsNotDue()
    {
        // Arrange
        var replacement = Replacement([Rewrap(_personal), Rewrap(_project), Rewrap(_later), Successor(_later)]);

        // Act
        var refusal = replacement.Check(Keys, Due(), []);

        // Assert
        Assert.Equal(KeyReplacementRefusal.KeyNotDue, refusal);
    }

    [UnitFact]
    public void GivenAKeyReplacedAlready_WhenTheReplacementGivesItAnotherSuccessor_ThenTheKeyIsNotDue()
    {
        // Arrange
        _project.ReplacedAt = s_now;
        var replacement = Replacement([Rewrap(_personal), Rewrap(_project), Rewrap(_later), Successor(_project)]);

        // Act
        var refusal = replacement.Check(Keys, Due(_project), []);

        // Assert
        Assert.Equal(KeyReplacementRefusal.KeyNotDue, refusal);
    }

    [UnitFact]
    public void GivenTwoSuccessorsForOneKey_WhenChecked_ThenTheKeyIsNotDue()
    {
        // Arrange
        var replacement = Replacement([Rewrap(_personal), Rewrap(_project), Rewrap(_later), Successor(_project),
            Successor(_project)]);

        // Act
        var refusal = replacement.Check(Keys, Due(_project), []);

        // Assert
        Assert.Equal(KeyReplacementRefusal.KeyNotDue, refusal);
    }

    [UnitTheory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void GivenASuccessorOfAnotherKindOrUnderAKnownIdentifier_WhenChecked_ThenTheKeyIsInvalid(bool takenId,
        bool otherKind)
    {
        // Arrange
        var successor = Successor(_project, takenId ? _later.PublicId : null,
            otherKind ? ContentKeyKind.Personal : null);
        var rewrapped = otherKind || takenId
            ? Rewrap(_personal)
            : new ReplacementKey(new WrappedContentKey(_personal.PublicId, Bytes(73), ContentKeyKind.Project), null);
        var replacement = Replacement([rewrapped, Rewrap(_project), Rewrap(_later), successor]);

        // Act
        var refusal = replacement.Check(Keys, Due(_project), []);

        // Assert
        Assert.Equal(KeyReplacementRefusal.KeyInvalid, refusal);
    }

    [UnitFact]
    public void GivenARetiredKey_WhenTheReplacementLeavesItOut_ThenItIsNotOneToWrapAgain()
    {
        // Arrange
        _later.ReplacedAt = s_now;
        _later.Retire(s_now);
        var replacement = Replacement([Rewrap(_personal), Rewrap(_project)]);

        // Act
        var refusal = replacement.Check(Keys, Due(), []);

        // Assert
        Assert.Equal(KeyReplacementRefusal.None, refusal);
    }

    [UnitTheory]
    [InlineData("full")]
    [InlineData("agent")]
    public void GivenARemainingDeviceLeftWithoutItsKeys_WhenChecked_ThenTheKeysChanged(string which)
    {
        // Arrange: a device paired meanwhile is not sealed what it needs.
        var personal = Successor(_personal);
        var project = Successor(_project);
        KeySeal[] seals = which == "full"
            ? [new KeySeal(_agent.PublicId, project.Key.PublicId, Bytes(120))]
            : [ToFull];
        var replacement = Replacement([Rewrap(_personal), Rewrap(_project), Rewrap(_later), personal, project], seals);

        // Act
        var refusal = replacement.Check(Keys, Due(_personal, _project), [_full, _agent]);

        // Assert
        Assert.Equal(KeyReplacementRefusal.KeysChanged, refusal);
    }

    [UnitTheory]
    [InlineData("unknown")]
    [InlineData("vault-key-to-agent")]
    [InlineData("content-key-to-full")]
    [InlineData("key-the-agent-did-not-hold")]
    public void GivenASealToADeviceThatMayNotHoldIt_WhenChecked_ThenTheSealIsInvalid(string which)
    {
        // Arrange
        var personal = Successor(_personal);
        var project = Successor(_project);
        var seal = which switch
        {
            "unknown" => new KeySeal(Guid.NewGuid(), null, Bytes(120)),
            "vault-key-to-agent" => new KeySeal(_agent.PublicId, null, Bytes(120)),
            "content-key-to-full" => new KeySeal(_full.PublicId, project.Key.PublicId, Bytes(120)),
            _ => new KeySeal(_agent.PublicId, personal.Key.PublicId, Bytes(120))
        };
        var replacement = Replacement([Rewrap(_personal), Rewrap(_project), Rewrap(_later), personal, project], seal,
            ToFull, new KeySeal(_agent.PublicId, project.Key.PublicId, Bytes(121)));

        // Act
        var refusal = replacement.Check(Keys, Due(_personal, _project), [_full, _agent]);

        // Assert
        Assert.Equal(KeyReplacementRefusal.SealInvalid, refusal);
    }

    [UnitTheory]
    [InlineData("no-keys")]
    [InlineData("repeated-key")]
    [InlineData("repeated-seal")]
    [InlineData("small-seal")]
    [InlineData("bad-envelope")]
    [InlineData("version")]
    public void GivenAReplacementOutOfBounds_WhenItsBoundsAreChecked_ThenItIsNotWithinThem(string which)
    {
        // Arrange
        var key = Rewrap(_personal);
        var seal = new KeySeal(_full.PublicId, null, Bytes(120));
        var replacement = which switch
        {
            "no-keys" => Replacement([]),
            "repeated-key" => Replacement([key, key]),
            "repeated-seal" => Replacement([key], seal, seal),
            "small-seal" => Replacement([key], new KeySeal(_full.PublicId, null, Bytes(10))),
            "bad-envelope" => Replacement([key]) with { Passphrase = new WrappedVaultKey([], Bytes(16), 3, 1024 * 1024) },
            _ => Replacement([key]) with { VaultKeyVersion = 0 }
        };

        // Act
        var within = replacement.IsWithinBounds;

        // Assert
        Assert.False(within);
    }
}
