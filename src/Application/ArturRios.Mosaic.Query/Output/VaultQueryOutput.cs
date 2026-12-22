using ArturRios.Mediator.Query;

namespace ArturRios.Mosaic.Query.Output;

/// <summary>
///     An account's vault envelopes as the server keeps them (UC-10 step 2, FR-VK-07): the vault key wrapped by the
///     passphrase and by the recovery key, each with its Argon2id salt and limits, so the device derives the same key
///     again (NFR-06). Nothing in it can be read without the passphrase or the recovery key, which never reach the server
///     (FR-VK-14); it is never logged (NFR-10).
/// </summary>
public class VaultQueryOutput : QueryOutput
{
    /// <summary>The vault key wrapped by a key derived from the vault passphrase.</summary>
    public VaultEnvelopeOutput PassphraseEnvelope { get; init; } = new();

    /// <summary>The vault key wrapped by a key derived from the recovery key (UC-13).</summary>
    public VaultEnvelopeOutput RecoveryEnvelope { get; init; } = new();

    /// <summary>
    ///     The version of the vault key both envelopes hold (UC-59): 1 for the vault's first key, one more at each key
    ///     replacement. A replacement names it, so of two only one is stored.
    /// </summary>
    public int VaultKeyVersion { get; init; }

    /// <summary>
    ///     When the server deleted the vault after its subscription ended (UC-76 step 3), answered with 410 instead of the
    ///     envelopes; <see langword="null" /> otherwise.
    /// </summary>
    public DateTimeOffset? VaultDeletedAt { get; init; }
}

/// <summary>An envelope as the device sent it: the wrapped vault key, in base64, and the derivation's salt and limits.</summary>
public class VaultEnvelopeOutput
{
    /// <summary>The vault key, encrypted on the device, in base64.</summary>
    public string WrappedKey { get; init; } = string.Empty;

    /// <summary>The Argon2id salt, in base64.</summary>
    public string Salt { get; init; } = string.Empty;

    /// <summary>The Argon2id operations limit.</summary>
    public int OpsLimit { get; init; }

    /// <summary>The Argon2id memory limit, in bytes.</summary>
    public long MemLimit { get; init; }
}
