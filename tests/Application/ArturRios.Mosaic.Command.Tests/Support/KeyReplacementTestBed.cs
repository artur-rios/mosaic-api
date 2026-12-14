using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Vault;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Util.Test.Mock;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Support;

/// <summary>
///     An account whose full device was removed (UC-59): its vault at version 1, a personal and a project key, the full
///     device replacing them, an agent device holding the project's key, and the keys due. The repositories are fakes.
/// </summary>
public sealed class KeyReplacementTestBed
{
    public KeyReplacementTestBed()
    {
        Account = Account.Open(Guid.NewGuid(), SignInTestBed.Now.AddDays(-9));
        Bed.Accounts.CreateAsync(Account).GetAwaiter().GetResult();
        Envelopes.CreateRangeAsync(
        [
            VaultEnvelope.Of(Account.Id, VaultEnvelopeKind.Passphrase, Envelope(1), SignInTestBed.Now),
            VaultEnvelope.Of(Account.Id, VaultEnvelopeKind.Recovery, Envelope(3), SignInTestBed.Now)
        ]).GetAwaiter().GetResult();
        Personal = Key(ContentKeyKind.Personal, 7);
        Project = Key(ContentKeyKind.Project, 9);
        Caller = SignIn(DeviceKind.Full, "Laptop");
        Agent = SignIn(DeviceKind.Agent, "Build server");
        var grant = new DeviceKeyGrant
        {
            Device = Agent,
            DeviceId = Agent.Id,
            Kind = DeviceKeyGrantKind.ContentKey,
            ContentKey = Project,
            ContentKeyId = Project.Id,
            SealedKey = Sealed(1)
        };
        Agent.KeyGrants.Add(grant);
        Grants.CreateAsync(grant).GetAwaiter().GetResult();
        Removed = SignIn(DeviceKind.Full, "Lost phone");
        Removed.Remove(SignInTestBed.Now, vaultExists: true, [Personal, Project]);

        foreach (var due in Account.PendingKeyReplacements)
        {
            Pending.CreateAsync(due).GetAwaiter().GetResult();
        }
    }

    public SignInTestBed Bed { get; } = new();
    public AsyncFakeRepository<VaultEnvelope, long> Envelopes { get; } = new();
    public AsyncFakeRepository<ContentKey, long> ContentKeys { get; } = new();
    public AsyncFakeRepository<DeviceKeyGrant, long> Grants { get; } = new();
    public AsyncFakeRepository<PendingKeyReplacement, long> Pending { get; } = new();
    public AsyncFakeRepository<KeyReplacementClaim, long> Claims { get; } = new();
    public AsyncFakeRepository<Item, long> Items { get; } = new();
    public RecordingUnitOfWork UnitOfWork { get; } = new();
    public Mock<ILiveConnections> Live { get; } = new();

    public Account Account { get; }
    public ContentKey Personal { get; }
    public ContentKey Project { get; }
    public Device Caller { get; }
    public Device Agent { get; }
    public Device Removed { get; }

    public static WrappedVaultKey Envelope(byte fill) =>
        new([.. Enumerable.Repeat(fill, 73)], [.. Enumerable.Repeat((byte)(fill + 1), 16)], VaultCommands.OpsLimit,
            VaultCommands.MemLimit);

    public static byte[] Sealed(byte fill) => [.. Enumerable.Repeat(fill, 120)];

    private ContentKey Key(ContentKeyKind kind, byte fill)
    {
        var key = ContentKey.Of(Account.Id, new WrappedContentKey(Guid.NewGuid(), [.. Enumerable.Repeat(fill, 73)], kind));
        key.Account = Account;
        ContentKeys.CreateAsync(key).GetAwaiter().GetResult();

        return key;
    }

    private Device SignIn(DeviceKind kind, string name)
    {
        var key = new byte[DeviceRegistration.PublicKeyLength];
        var client = kind == DeviceKind.Agent ? DeviceClient.Cli : DeviceClient.App;
        var device = Account.SignInDevice(new DeviceRegistration(name, DevicePlatform.Linux, client, kind, key, key),
            new RenewalGrant([1], SignInTestBed.Now.AddDays(30)), SignInTestBed.Now.AddDays(-5));
        Bed.Devices.CreateAsync(device).GetAwaiter().GetResult();

        return device;
    }

    public async Task ClaimAsync(Device? device = null)
    {
        var claim = new KeyReplacementClaim { Account = Account, AccountId = Account.Id };
        claim.GiveTo(device ?? Caller, Bed.Clock.GetUtcNow());
        await Claims.CreateAsync(claim);
    }

    /// <summary>Every current key wrapped again, a successor for each, the vault key to the caller and the project's to the agent.</summary>
    public ReplaceVaultKeyCommand Replacement(Guid personalSuccessor, Guid projectSuccessor,
        Action<ReplaceVaultKeyCommand>? change = null)
    {
        var command = new ReplaceVaultKeyCommand
        {
            AccountId = Account.PublicId,
            DeviceId = Caller.PublicId,
            VaultKeyVersion = 1,
            PassphraseEnvelope = VaultCommands.Envelope(21),
            RecoveryEnvelope = VaultCommands.Envelope(23),
            ContentKeys =
            [
                VaultCommands.ContentKey(Personal.PublicId, 31, VaultCommands.Personal),
                VaultCommands.ContentKey(Project.PublicId, 32, VaultCommands.Project),
                With(VaultCommands.ContentKey(personalSuccessor, 33, VaultCommands.Personal), Personal),
                With(VaultCommands.ContentKey(projectSuccessor, 34, VaultCommands.Project), Project)
            ],
            SealedKeys =
            [
                Seal(Caller, null, 41),
                Seal(Agent, projectSuccessor, 42)
            ]
        };
        change?.Invoke(command);

        return command;
    }

    private static ContentKeyInput With(ContentKeyInput input, ContentKey replaced)
    {
        input.Replaces = replaced.PublicId.ToString();

        return input;
    }

    public static SealedKeyInput Seal(Device device, Guid? contentKeyId, byte fill) => new()
    {
        DeviceId = device.PublicId.ToString(),
        ContentKeyId = contentKeyId?.ToString(),
        SealedKey = Convert.ToBase64String(Sealed(fill))
    };
}
