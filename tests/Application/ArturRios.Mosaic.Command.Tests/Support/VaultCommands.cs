using ArturRios.Mosaic.Command.Input;

namespace ArturRios.Mosaic.Command.Tests.Support;

/// <summary>
///     A vault's creation as a device sends it (UC-09 step 4): random bytes stand for the wrapped keys, which the server
///     cannot tell from ciphertext, and the Argon2id limits are libsodium's moderate ones.
/// </summary>
public static class VaultCommands
{
    public const int OpsLimit = 3;
    public const long MemLimit = 256L * 1024 * 1024;

    public static readonly Guid PersonalKey = Guid.Parse("5d2a9e1c-7b44-4c1a-8f3e-2a6b9c0d1e2f");

    public static string Bytes(int length, byte fill) => Convert.ToBase64String(Enumerable.Repeat(fill, length).ToArray());

    public static VaultEnvelopeInput Envelope(byte fill = 1, Action<VaultEnvelopeInput>? change = null)
    {
        var envelope = new VaultEnvelopeInput
        {
            WrappedKey = Bytes(73, fill),
            Salt = Bytes(16, (byte)(fill + 1)),
            OpsLimit = OpsLimit,
            MemLimit = MemLimit
        };
        change?.Invoke(envelope);

        return envelope;
    }

    public const string Personal = "Personal";
    public const string Project = "Project";

    /// <summary>The personal content key, unless <paramref name="kind" /> says otherwise.</summary>
    public static ContentKeyInput ContentKey(Guid? id = null, byte fill = 7, string? kind = Personal) =>
        new() { Id = (id ?? PersonalKey).ToString(), Kind = kind, WrappedKey = Bytes(73, fill) };

    /// <summary>A project's content key.</summary>
    public static ContentKeyInput ProjectKey(Guid? id = null, byte fill = 9) =>
        ContentKey(id ?? Guid.NewGuid(), fill, Project);

    /// <summary>A device of the vault's previous remote, as a device moving the vault carries it (UC-55 step 2).</summary>
    public static FormerDeviceInput FormerDevice(Guid? id = null, string? name = "Laptop", string kind = "Full",
        byte fill = 11) =>
        new() { Id = (id ?? Guid.NewGuid()).ToString(), Kind = kind, Name = name, SigningPublicKey = Bytes(32, fill) };

    public static CreateVaultCommand Create(Guid accountId, Action<CreateVaultCommand>? change = null)
    {
        var command = new CreateVaultCommand
        {
            AccountId = accountId,
            PassphraseEnvelope = Envelope(1),
            RecoveryEnvelope = Envelope(3),
            ContentKeys = [ContentKey()]
        };
        change?.Invoke(command);

        return command;
    }

    /// <summary>
    ///     A passphrase change (UC-12 step 4): the new envelope, wrapped with a fresh salt, and the wrapped key of the
    ///     envelope it replaces, <see cref="Envelope" />(1)'s, which <see cref="Create" /> stores.
    /// </summary>
    public static ReplacePassphraseEnvelopeCommand Replace(Guid accountId,
        Action<ReplacePassphraseEnvelopeCommand>? change = null)
    {
        var command = new ReplacePassphraseEnvelopeCommand
        {
            AccountId = accountId,
            PassphraseEnvelope = Envelope(5),
            ReplacedWrappedKey = Envelope(1).WrappedKey
        };
        change?.Invoke(command);

        return command;
    }

    /// <summary>
    ///     Storing a new project's content key (UC-28 step 3): <see cref="ProjectKey" />'s identifier, kind and wrapped key,
    ///     as <c>PUT /api/keys/{id}</c> sends them.
    /// </summary>
    public static CreateContentKeyCommand CreateKey(Guid accountId, Guid keyId, byte fill = 9,
        Action<CreateContentKeyCommand>? change = null)
    {
        var key = ProjectKey(keyId, fill);
        var command = new CreateContentKeyCommand
        {
            AccountId = accountId,
            Id = key.Id,
            Kind = key.Kind,
            WrappedKey = key.WrappedKey
        };
        change?.Invoke(command);

        return command;
    }
}
