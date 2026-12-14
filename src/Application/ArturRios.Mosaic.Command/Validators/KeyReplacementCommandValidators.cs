using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Domain.Pairings;
using ArturRios.Mosaic.Domain.Vault;
using ArturRios.Mosaic.Shared.Messages;
using FluentValidation;

namespace ArturRios.Mosaic.Command.Validators;

/// <summary>
///     A vault key's replacement (UC-59 steps 2–3): both envelopes, the vault key version replaced, every content key with
///     its kind and, for a successor, the key it replaces, and the keys sealed to the remaining devices, each naming its
///     device; all within the bounds the server keeps (<see cref="VaultKeyReplacement.IsWithinBounds" />).
/// </summary>
public class ReplaceVaultKeyCommandValidator : AbstractValidator<ReplaceVaultKeyCommand>
{
    public ReplaceVaultKeyCommandValidator()
    {
        RuleFor(x => x).Must(x => TryRead(x, out _)).WithMessage(VaultMessages.KeyReplacementInvalid);
    }

    /// <summary>The replacement <paramref name="command" /> holds, when every part of it is one Mosaic makes.</summary>
    public static bool TryRead(ReplaceVaultKeyCommand command, out VaultKeyReplacement replacement)
    {
        replacement = null!;

        if (command.VaultKeyVersion is not { } version
            || !CreateVaultCommandValidator.TryRead(command.PassphraseEnvelope, out var passphrase)
            || !CreateVaultCommandValidator.TryRead(command.RecoveryEnvelope, out var recovery)
            || command.ContentKeys is not { Count: > 0 and <= VaultKeyReplacement.MaximumContentKeys } inputs
            || (command.SealedKeys?.Count ?? 0) > VaultKeyReplacement.MaximumSeals)
        {
            return false;
        }

        List<ReplacementKey> keys = [];

        foreach (var input in inputs)
        {
            if (!TryRead(input, out var key))
            {
                return false;
            }

            keys.Add(key);
        }

        List<KeySeal> seals = [];

        foreach (var input in command.SealedKeys ?? [])
        {
            if (!Guid.TryParseExact(input.DeviceId, "D", out var deviceId)
                || !ApprovePairingCommandValidator.TryRead(input, out var sealedKey))
            {
                return false;
            }

            seals.Add(new KeySeal(deviceId, sealedKey.ContentKeyId, sealedKey.Sealed));
        }

        replacement = new VaultKeyReplacement(passphrase, recovery, version, keys, seals);

        return replacement.IsWithinBounds;
    }

    /// <summary>A content key a replacement sends: one Mosaic makes, and, for a successor, the UUID of the key it replaces.</summary>
    public static bool TryRead(ContentKeyInput input, out ReplacementKey key)
    {
        key = null!;

        if (!CreateVaultCommandValidator.TryRead(input, out var wrapped))
        {
            return false;
        }

        Guid? replaces = null;

        if (input.Replaces is not null)
        {
            if (!Guid.TryParseExact(input.Replaces, "D", out var id) || id == wrapped.PublicId)
            {
                return false;
            }

            replaces = id;
        }

        key = new ReplacementKey(wrapped, replaces);

        return true;
    }
}

/// <summary>Keys sealed to one device (UC-59 step 3): from one to <see cref="MaximumKeys" />, each once, within bounds.</summary>
public class SealKeysCommandValidator : AbstractValidator<SealKeysCommand>
{
    /// <summary>The most keys sealed to one device at once: the vault key, or one per project.</summary>
    public const int MaximumKeys = 1000;

    public SealKeysCommandValidator()
    {
        RuleFor(x => x).Must(x => TryRead(x, out _)).WithMessage(VaultMessages.SealedKeysInvalid);
    }

    /// <summary>The keys <paramref name="command" /> seals, when each is one Mosaic makes and none is sent twice.</summary>
    public static bool TryRead(SealKeysCommand command, out List<SealedKey> keys)
    {
        keys = [];

        if (command.Keys is not { Count: > 0 and <= MaximumKeys } inputs)
        {
            return false;
        }

        foreach (var input in inputs)
        {
            if (!ApprovePairingCommandValidator.TryRead(input, out var key))
            {
                return false;
            }

            keys.Add(key);
        }

        return keys.Select(x => x.ContentKeyId).Distinct().Count() == keys.Count;
    }
}
