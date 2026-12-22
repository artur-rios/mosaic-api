using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Vault;
using ArturRios.Mosaic.Shared.Messages;
using FluentValidation;

namespace ArturRios.Mosaic.Command.Validators;

/// <summary>
///     A new project's content key (UC-28 step 3): a UUID, the kind <c>Project</c>, and a wrapped key within the bounds the
///     server keeps, as a vault's creation checks its keys (<see cref="CreateVaultCommandValidator" />). The personal key
///     is made only with the vault, so an account never holds two. The server cannot read the key, and does not try.
/// </summary>
public class CreateContentKeyCommandValidator : AbstractValidator<CreateContentKeyCommand>
{
    public CreateContentKeyCommandValidator()
    {
        RuleFor(x => x)
            .Cascade(CascadeMode.Stop)
            .Must(x => TryRead(x, out _)).WithMessage(VaultMessages.ContentKeyInvalid)
            .Must(x => x.Kind == nameof(ContentKeyKind.Project)).WithMessage(VaultMessages.ProjectKeyOnly)
            .Must(x => x.Replaces is null || TryReadReplaced(x, out _)).WithMessage(VaultMessages.ContentKeyInvalid);
    }

    /// <summary>The key <paramref name="command" /> holds, when it has a UUID, a kind and a wrapped key within bounds.</summary>
    public static bool TryRead(CreateContentKeyCommand command, out WrappedContentKey key) =>
        CreateVaultCommandValidator.TryRead(
            new ContentKeyInput { Id = command.Id, Kind = command.Kind, WrappedKey = command.WrappedKey }, out key);

    /// <summary>The key a key replacement's successor replaces (UC-59 step 3): a UUID, other than the successor's own.</summary>
    public static bool TryReadReplaced(CreateContentKeyCommand command, out Guid replaced) =>
        Guid.TryParseExact(command.Replaces, "D", out replaced) && command.Id != command.Replaces
                                                               && replaced != Guid.Empty;
}
