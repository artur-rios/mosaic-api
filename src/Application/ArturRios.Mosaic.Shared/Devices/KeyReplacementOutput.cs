using ArturRios.Mosaic.Domain.Entities;

namespace ArturRios.Mosaic.Shared.Devices;

/// <summary>
///     The keys removed devices held that are due to be replaced (UC-14 step 4, FR-VK-19, FR-VK-20), until the key
///     replacement (UC-59) replaces them: what every full device of the account reads with the device list.
/// </summary>
public class KeyReplacementOutput
{
    /// <summary>Whether the vault key is due, with every content key: a removed full device held them.</summary>
    public bool VaultKey { get; init; }

    /// <summary>The content keys due that removed agent devices held, sorted; none when <see cref="VaultKey" /> covers them.</summary>
    public List<Guid> ContentKeyIds { get; init; } = [];

    /// <summary>Whether any key is due.</summary>
    public bool Due => VaultKey || ContentKeyIds.Count > 0;

    /// <summary>The answer for the pending replacements <paramref name="pending" /> of one account.</summary>
    public static KeyReplacementOutput Of(IEnumerable<PendingKeyReplacement> pending)
    {
        ArgumentNullException.ThrowIfNull(pending);

        var list = pending.ToList();
        var vaultKey = list.Any(x => x.IsVaultKey);

        return new KeyReplacementOutput
        {
            VaultKey = vaultKey,
            ContentKeyIds = vaultKey
                ? []
                : [.. list.Where(x => x.ContentKey is not null).Select(x => x.ContentKey!.PublicId).Distinct().Order()]
        };
    }
}
