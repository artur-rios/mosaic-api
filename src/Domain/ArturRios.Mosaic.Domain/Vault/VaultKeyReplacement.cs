using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Pairings;

namespace ArturRios.Mosaic.Domain.Vault;

/// <summary>
///     A content key as a key replacement sends it (UC-59 step 3): wrapped by the new vault key, either one the account
///     keeps already, wrapped again, or the successor of <paramref name="Replaces" />, a key a removed device held.
/// </summary>
public sealed record ReplacementKey(WrappedContentKey Key, Guid? Replaces);

/// <summary>
///     A key a key replacement seals to a remaining device (UC-59 step 3, FR-VK-18): the new vault key to a full device
///     (<paramref name="ContentKeyId" /> <see langword="null" />), or a new content key to an agent device that held the
///     key it replaces.
/// </summary>
public sealed record KeySeal(Guid DeviceId, Guid? ContentKeyId, byte[] Sealed)
{
    /// <summary>Whether it is of a size the server keeps.</summary>
    public bool IsWithinBounds => DeviceId != Guid.Empty && new SealedKey(ContentKeyId, Sealed).IsWithinBounds;
}

/// <summary>What refuses a key replacement's step, before anything changes.</summary>
public enum KeyReplacementRefusal
{
    None,

    /// <summary>The keys it names are not the ones the account keeps now: another device changed them meanwhile.</summary>
    KeysChanged,

    /// <summary>It replaces a key that is not due, or that has a successor already.</summary>
    KeyNotDue,

    /// <summary>A key it sends is not one the account may keep: another key has its identifier, or its kind differs.</summary>
    KeyInvalid,

    /// <summary>It seals a key to a device that is not one of the account's devices signed in, or of the wrong kind.</summary>
    SealInvalid
}

/// <summary>
///     The vault key's replacement (UC-59 steps 2–3, FR-VK-19, FR-VK-20), stored in one operation: both envelopes around
///     the new vault key, each with a fresh salt; every content key the account keeps, wrapped again by the new vault key;
///     a successor for every key due; and the keys sealed to the remaining devices. It names the vault key version it
///     replaces, so of two replacements only one is stored.
/// </summary>
/// <remarks>The server reads none of the keys: it checks their shape, and that they fit the account's keys and devices.</remarks>
public sealed record VaultKeyReplacement(
    WrappedVaultKey Passphrase,
    WrappedVaultKey Recovery,
    int VaultKeyVersion,
    IReadOnlyList<ReplacementKey> ContentKeys,
    IReadOnlyList<KeySeal> Seals)
{
    /// <summary>The most content keys one replacement sends: twice a vault's, its keys and their successors.</summary>
    public const int MaximumContentKeys = 2 * NewVault.MaximumContentKeys;

    /// <summary>The most keys one replacement seals.</summary>
    public const int MaximumSeals = 2000;

    /// <summary>
    ///     Whether both envelopes, every key and every seal are within bounds, no two keys share an identifier and no device
    ///     is sealed the same key twice.
    /// </summary>
    public bool IsWithinBounds =>
        Passphrase.IsWithinBounds
        && Recovery.IsWithinBounds
        && VaultKeyVersion >= 1
        && ContentKeys is { Count: > 0 and <= MaximumContentKeys }
        && ContentKeys.All(key => key.Key.IsWithinBounds && key.Replaces != Guid.Empty)
        && ContentKeys.Select(key => key.Key.PublicId).Distinct().Count() == ContentKeys.Count
        && Seals.Count <= MaximumSeals
        && Seals.All(seal => seal.IsWithinBounds)
        && Seals.Select(seal => (seal.DeviceId, seal.ContentKeyId)).Distinct().Count() == Seals.Count;

    /// <summary>The keys it wraps again: those the account keeps.</summary>
    public IEnumerable<WrappedContentKey> Rewrapped => ContentKeys.Where(x => x.Replaces is null).Select(x => x.Key);

    /// <summary>The successors it stores, each with the key it replaces.</summary>
    public IEnumerable<ReplacementKey> Successors => ContentKeys.Where(x => x.Replaces is not null);

    /// <summary>
    ///     What refuses it against the account's <paramref name="keys" /> (every one, retired too), the keys
    ///     <paramref name="due" /> and its devices signed in, <paramref name="devices" />, with their grants: every key kept
    ///     is wrapped again, with its kind; every key due without a successor gets one, of its kind, under an identifier the
    ///     account never had; and the new vault key goes to every full device and to them only, the successor of a key to
    ///     every agent device that held it and to them only.
    /// </summary>
    public KeyReplacementRefusal Check(IReadOnlyCollection<ContentKey> keys, IReadOnlyCollection<PendingKeyReplacement> due,
        IReadOnlyCollection<Device> devices)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(due);
        ArgumentNullException.ThrowIfNull(devices);

        var live = keys.Where(x => x.IsLive).ToDictionary(x => x.PublicId);
        var rewrapped = Rewrapped.ToList();

        if (rewrapped.Count != live.Count || !rewrapped.All(x => live.ContainsKey(x.PublicId)))
        {
            return KeyReplacementRefusal.KeysChanged;
        }

        if (rewrapped.Any(x => live[x.PublicId].Kind != x.Kind))
        {
            return KeyReplacementRefusal.KeyInvalid;
        }

        var dueIds = due.Where(x => x.ContentKeyId is not null).Select(x => x.ContentKeyId!.Value).ToHashSet();
        var successors = Successors.ToList();

        foreach (var successor in successors)
        {
            if (keys.Any(x => x.PublicId == successor.Key.PublicId))
            {
                return KeyReplacementRefusal.KeyInvalid;
            }

            if (!live.TryGetValue(successor.Replaces!.Value, out var replaced) || !replaced.IsCurrent
                                                                                || !dueIds.Contains(replaced.Id))
            {
                return KeyReplacementRefusal.KeyNotDue;
            }

            if (replaced.Kind != successor.Key.Kind)
            {
                return KeyReplacementRefusal.KeyInvalid;
            }
        }

        if (successors.Select(x => x.Replaces).Distinct().Count() != successors.Count)
        {
            return KeyReplacementRefusal.KeyNotDue;
        }

        // Every key due that has no successor yet gets one: the new vault key replaces every key a removed device held.
        var replacedIds = successors.Select(x => x.Replaces!.Value).ToHashSet();

        if (live.Values.Any(x => x.IsCurrent && dueIds.Contains(x.Id) && !replacedIds.Contains(x.PublicId)))
        {
            return KeyReplacementRefusal.KeysChanged;
        }

        return CheckSeals(successors, devices);
    }

    private KeyReplacementRefusal CheckSeals(List<ReplacementKey> successors, IReadOnlyCollection<Device> devices)
    {
        var byId = devices.ToDictionary(x => x.PublicId);

        foreach (var seal in Seals)
        {
            if (!byId.TryGetValue(seal.DeviceId, out var device))
            {
                return KeyReplacementRefusal.SealInvalid;
            }

            if (seal.ContentKeyId is null)
            {
                if (device.Kind != DeviceKind.Full)
                {
                    return KeyReplacementRefusal.SealInvalid;
                }

                continue;
            }

            var successor = successors.FirstOrDefault(x => x.Key.PublicId == seal.ContentKeyId);

            if (device.Kind != DeviceKind.Agent || successor is null || !Held(device, successor.Replaces!.Value))
            {
                return KeyReplacementRefusal.SealInvalid;
            }
        }

        // Every remaining device gets what it needs to keep reading: a full device the new vault key, an agent device the
        // successor of each key it held. A device paired meanwhile is missing, and the device replacing reads them again.
        var sealedTo = Seals.Select(x => (x.DeviceId, x.ContentKeyId)).ToHashSet();
        var complete = devices.All(device => device.Kind == DeviceKind.Full
            ? sealedTo.Contains((device.PublicId, null))
            : successors.Where(x => Held(device, x.Replaces!.Value))
                .All(x => sealedTo.Contains((device.PublicId, x.Key.PublicId))));

        return complete ? KeyReplacementRefusal.None : KeyReplacementRefusal.KeysChanged;
    }

    private static bool Held(Device device, Guid keyId) =>
        device.KeyGrants.Any(grant => grant.Kind == DeviceKeyGrantKind.ContentKey && grant.ContentKey?.PublicId == keyId);
}
