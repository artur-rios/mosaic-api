using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Vault;
using ArturRios.Mosaic.Shared.Messages;
using FluentValidation;

namespace ArturRios.Mosaic.Command.Validators;

/// <summary>
///     The keys of a vault's creation (UC-09 step 4): both envelopes, each a wrapped key, a salt and Argon2id limits within
///     the bounds the server keeps, and from one to <see cref="NewVault.MaximumContentKeys" /> content keys, each with its
///     own UUID, a kind and a wrapped key, exactly one of them the personal key. The server cannot read any of them, and
///     does not try: it checks their shape only.
/// </summary>
public class CreateVaultCommandValidator : AbstractValidator<CreateVaultCommand>
{
    public CreateVaultCommandValidator()
    {
        RuleFor(x => x)
            .Must(x => x.PassphraseEnvelope is not null && x.RecoveryEnvelope is not null)
            .WithMessage(VaultMessages.EnvelopesRequired);

        RuleFor(x => x.PassphraseEnvelope)
            .Must(envelope => TryRead(envelope, out _)).When(x => x.PassphraseEnvelope is not null)
            .WithMessage(VaultMessages.EnvelopeInvalid);

        RuleFor(x => x.RecoveryEnvelope)
            .Must(envelope => TryRead(envelope, out _)).When(x => x.RecoveryEnvelope is not null)
            .WithMessage(VaultMessages.EnvelopeInvalid);

        RuleFor(x => x.ContentKeys)
            .Cascade(CascadeMode.Stop)
            .Must(keys => keys is { Count: > 0 }).WithMessage(VaultMessages.ContentKeysRequired)
            .Must(keys => keys!.Count <= NewVault.MaximumContentKeys).WithMessage(VaultMessages.TooManyContentKeys)
            .Must(keys => keys!.All(key => TryRead(key, out _))).WithMessage(VaultMessages.ContentKeyInvalid)
            .Must(keys => keys!.Select(key => Guid.ParseExact(key.Id!, "D")).Distinct().Count() == keys!.Count)
            .WithMessage(VaultMessages.ContentKeyRepeated)
            .Must(keys => NewVault.HasOnePersonalKey(keys!.Select(key => ParseKind(key.Kind)!.Value)))
            .WithMessage(VaultMessages.PersonalKeyRequired);
    }

    /// <summary>The envelope <paramref name="input" /> holds, when it is complete and within bounds.</summary>
    public static bool TryRead(VaultEnvelopeInput? input, out WrappedVaultKey key)
    {
        key = new WrappedVaultKey([], [], 0, 0);

        if (input is not { OpsLimit: { } opsLimit, MemLimit: { } memLimit }
            || !TryDecode(input.WrappedKey, WrappedVaultKey.MaximumWrappedKeyLength, out var wrapped)
            || !TryDecode(input.Salt, WrappedVaultKey.MaximumSaltLength, out var salt))
        {
            return false;
        }

        key = new WrappedVaultKey(wrapped, salt, opsLimit, memLimit);

        return key.IsWithinBounds;
    }

    /// <summary>The content key <paramref name="input" /> holds, when it has a UUID and a wrapped key within bounds.</summary>
    public static bool TryRead(ContentKeyInput? input, out WrappedContentKey key)
    {
        key = new WrappedContentKey(Guid.Empty, [], default);

        if (input is null
            || !Guid.TryParseExact(input.Id, "D", out var id)
            || ParseKind(input.Kind) is not { } kind
            || !TryDecode(input.WrappedKey, WrappedContentKey.MaximumWrappedKeyLength, out var wrapped))
        {
            return false;
        }

        key = new WrappedContentKey(id, wrapped, kind);

        return key.IsWithinBounds;
    }

    /// <summary>The kind <paramref name="text" /> names, exactly as the specification writes it; null for anything else.</summary>
    private static ContentKeyKind? ParseKind(string? text) => text switch
    {
        nameof(ContentKeyKind.Personal) => ContentKeyKind.Personal,
        nameof(ContentKeyKind.Project) => ContentKeyKind.Project,
        _ => null
    };

    /// <summary>Base64 of one to <paramref name="maximumLength" /> bytes.</summary>
    internal static bool TryDecode(string? text, int maximumLength, out byte[] bytes)
    {
        bytes = [];

        if (string.IsNullOrEmpty(text) || text.Length > (maximumLength + 2) / 3 * 4)
        {
            return false;
        }

        var buffer = new byte[maximumLength + 3];

        if (!Convert.TryFromBase64String(text, buffer, out var written) || written is 0 || written > maximumLength)
        {
            return false;
        }

        bytes = buffer[..written];

        return true;
    }
}
