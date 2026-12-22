using ArturRios.Mosaic.Domain.Entities;

namespace ArturRios.Mosaic.Shared.Devices;

/// <summary>
///     The keys removed devices held that are due to be replaced (UC-14 step 4, FR-VK-19, FR-VK-20), until the key
///     replacement (UC-59) replaces and retires them, and the replacement under way: what every full device of the account
///     reads with the device list.
/// </summary>
public class KeyReplacementOutput
{
    /// <summary>Whether the vault key is due: a removed full device held it, and with it every content key.</summary>
    public bool VaultKey { get; init; }

    /// <summary>
    ///     The content keys due that have no successor yet, sorted: those removed agent devices held, and, with
    ///     <see cref="VaultKey" />, every key the vault kept when the full device was removed.
    /// </summary>
    public List<Guid> ContentKeyIds { get; init; } = [];

    /// <summary>
    ///     The keys due that have a successor already, sorted: a replacement stored their successors, and retires them once
    ///     no item the vault keeps is encrypted with them (UC-59 step 5). Any full device may finish that.
    /// </summary>
    public List<Guid> RetiringKeyIds { get; init; } = [];

    /// <summary>The device replacing the keys now, while its claim lasts; <see langword="null" /> when none is.</summary>
    public KeyReplacementClaimOutput? Claim { get; init; }

    /// <summary>Whether any key is due to be replaced.</summary>
    public bool Due => VaultKey || ContentKeyIds.Count > 0;

    /// <summary>
    ///     The answer for the pending replacements <paramref name="pending" /> of one account, their content keys loaded, and
    ///     its live <paramref name="claim" />, if any.
    /// </summary>
    public static KeyReplacementOutput Of(IEnumerable<PendingKeyReplacement> pending, KeyReplacementClaimOutput? claim = null)
    {
        ArgumentNullException.ThrowIfNull(pending);

        var keys = pending.Where(x => x.ContentKey is { RetiredAt: null }).Select(x => x.ContentKey!).ToList();

        return new KeyReplacementOutput
        {
            VaultKey = pending.Any(x => x.IsVaultKey),
            ContentKeyIds = [.. keys.Where(x => x.ReplacedAt is null).Select(x => x.PublicId).Distinct().Order()],
            RetiringKeyIds = [.. keys.Where(x => x.ReplacedAt is not null).Select(x => x.PublicId).Distinct().Order()],
            Claim = claim
        };
    }
}

/// <summary>The device replacing the vault's keys (UC-59), and until when its claim lasts unless it renews it.</summary>
public sealed record KeyReplacementClaimOutput(Guid DeviceId, string? DeviceName, DateTimeOffset ExpiresAt);
