namespace ArturRios.Mosaic.Domain.Pairings;

/// <summary>
///     A key sealed on a device to another device's X25519 public key (FR-VK-18): a libsodium sealed box, which only the
///     holder of the matching private key opens. The server stores and forwards it, and cannot read it (FR-VK-10).
/// </summary>
/// <param name="ContentKeyId">
///     The content key it holds, for an agent device; <see langword="null" /> for the vault key, which a full device
///     receives.
/// </param>
/// <param name="Sealed">The sealed box, as the device made it.</param>
public sealed record SealedKey(Guid? ContentKeyId, byte[] Sealed)
{
    /// <summary>A sealed box's own bytes (its ephemeral public key and tag) and a 32-byte key.</summary>
    public const int MinimumLength = 48 + 32;

    /// <summary>Far more than a key with what binds it to its kind and identifier needs.</summary>
    public const int MaximumLength = 512;

    /// <summary>Whether it is of a size the server keeps.</summary>
    public bool IsWithinBounds => Sealed is { Length: >= MinimumLength and <= MaximumLength };
}
