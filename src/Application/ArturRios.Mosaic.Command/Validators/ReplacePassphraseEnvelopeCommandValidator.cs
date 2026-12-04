using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Domain.Vault;
using ArturRios.Mosaic.Shared.Messages;
using FluentValidation;

namespace ArturRios.Mosaic.Command.Validators;

/// <summary>
///     A passphrase change (UC-12 step 4): the new envelope, a wrapped key, a salt and Argon2id limits within the bounds
///     the server keeps, as a vault's creation checks them, and the wrapped key of the envelope it replaces, base64 of a
///     size an envelope holds. The server cannot read any of them, and does not try: it checks their shape only.
/// </summary>
public class ReplacePassphraseEnvelopeCommandValidator : AbstractValidator<ReplacePassphraseEnvelopeCommand>
{
    public ReplacePassphraseEnvelopeCommandValidator()
    {
        RuleFor(x => x)
            .Must(x => x.PassphraseEnvelope is not null && x.ReplacedWrappedKey is not null)
            .WithMessage(VaultMessages.PassphraseEnvelopeRequired);

        RuleFor(x => x.PassphraseEnvelope)
            .Must(envelope => CreateVaultCommandValidator.TryRead(envelope, out _))
            .When(x => x is { PassphraseEnvelope: not null, ReplacedWrappedKey: not null })
            .WithMessage(VaultMessages.EnvelopeInvalid);

        RuleFor(x => x.ReplacedWrappedKey)
            .Must(replaced => TryReadReplaced(replaced, out _))
            .When(x => x is { PassphraseEnvelope: not null, ReplacedWrappedKey: not null })
            .WithMessage(VaultMessages.ReplacedKeyInvalid);
    }

    /// <summary>The wrapped key <paramref name="text" /> holds, when it is base64 of one to as many bytes as an envelope keeps.</summary>
    public static bool TryReadReplaced(string? text, out byte[] wrappedKey) =>
        CreateVaultCommandValidator.TryDecode(text, WrappedVaultKey.MaximumWrappedKeyLength, out wrappedKey);
}
