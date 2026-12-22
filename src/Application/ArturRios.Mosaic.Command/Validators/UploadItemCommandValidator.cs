using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Domain.Sync;
using ArturRios.Mosaic.Shared.Messages;
using FluentValidation;

namespace ArturRios.Mosaic.Command.Validators;

/// <summary>
///     An upload's shape (UC-15 step 2): an item and a content key named, a base revision of 1 or more when there is one,
///     a 64-byte signature in base64, and a content to read. The server cannot check the signature's meaning, and does not
///     try: the other devices do (FR-SY-21).
/// </summary>
public class UploadItemCommandValidator : AbstractValidator<UploadItemCommand>
{
    public UploadItemCommandValidator()
    {
        RuleFor(x => x.ItemId).NotEqual(Guid.Empty).WithMessage(ItemMessages.ItemIdRequired);
        RuleFor(x => x.ContentKeyId).NotEqual(Guid.Empty).WithMessage(ItemMessages.ContentKeyRequired);
        RuleFor(x => x.BaseRevision).GreaterThanOrEqualTo(1).When(x => x.BaseRevision is not null)
            .WithMessage(ItemMessages.BaseRevisionInvalid);
        RuleFor(x => x.Signature).Must(signature => TryReadSignature(signature, out _))
            .WithMessage(ItemMessages.SignatureInvalid);
        RuleFor(x => x.Content).NotNull().WithMessage(ItemMessages.ContentRequired);
    }

    /// <summary>The signature <paramref name="text" /> holds, when it is base64 of exactly 64 bytes.</summary>
    public static bool TryReadSignature(string? text, out byte[] signature)
    {
        signature = [];

        if (string.IsNullOrWhiteSpace(text) || text.Length > 128)
        {
            return false;
        }

        var buffer = new byte[96];

        if (!Convert.TryFromBase64String(text.Trim(), buffer, out var written) || written != NewRevision.SignatureLength)
        {
            return false;
        }

        signature = buffer[..written];

        return true;
    }
}
