using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Pairings;
using ArturRios.Mosaic.Shared.Messages;
using FluentValidation;

namespace ArturRios.Mosaic.Command.Validators;

/// <summary>
///     Opening a pairing (UC-11 step 1): a full device without projects, or an agent device with from one to
///     <see cref="Pairing.MaximumProjects" /> distinct content key identifiers (AF-07).
/// </summary>
public class OpenPairingCommandValidator : AbstractValidator<OpenPairingCommand>
{
    public OpenPairingCommandValidator()
    {
        RuleFor(x => x.DeviceKind)
            .Must(kind => RegisterDeviceInputValidator.TryParse<DeviceKind>(kind, out _))
            .WithMessage(PairingMessages.DeviceKindInvalid);

        RuleFor(x => x.ContentKeyIds)
            .Must(ids => ids is null or { Count: 0 })
            .When(x => x.DeviceKind == nameof(DeviceKind.Full))
            .WithMessage(PairingMessages.FullDeviceTakesNoProjects);

        RuleFor(x => x.ContentKeyIds)
            .Cascade(CascadeMode.Stop)
            .Must(ids => ids is { Count: > 0 }).WithMessage(PairingMessages.ProjectsRequired)
            .Must(ids => ids!.Count <= Pairing.MaximumProjects).WithMessage(PairingMessages.TooManyProjects)
            .Must(ids => ids!.All(id => Guid.TryParseExact(id, "D", out _))
                         && ids!.Select(id => Guid.ParseExact(id, "D")).Distinct().Count() == ids!.Count)
            .WithMessage(PairingMessages.ProjectUnknown)
            .When(x => x.DeviceKind == nameof(DeviceKind.Agent));
    }
}

/// <summary>
///     A new device asking to pair (UC-11 step 3): the typed code, or the QR code's pairing identifier and secret, never
///     both, and the device as a sign-in describes it.
/// </summary>
public class RequestPairingCommandValidator : AbstractValidator<RequestPairingCommand>
{
    public RequestPairingCommandValidator()
    {
        RuleFor(x => x)
            .Must(x => x.Code is not null ^ (x.PairingId is not null || x.Secret is not null))
            .WithMessage(PairingMessages.PairingSecretRequired);

        RuleFor(x => x.Code)
            .Must(code => PairingCodes.Normalize(code) is not null)
            .When(x => x.Code is not null && x.PairingId is null && x.Secret is null)
            .WithMessage(PairingMessages.PairingCodeInvalid);

        RuleFor(x => x)
            .Must(x => Guid.TryParseExact(x.PairingId, "D", out _)
                       && x.Secret is { Length: > 0 and <= PairingTokens.MaximumLength })
            .When(x => x.Code is null && (x.PairingId is not null || x.Secret is not null))
            .WithMessage(PairingMessages.PairingSecretRequired);

        RuleFor(x => x.Device)
            .NotNull().WithMessage(IdentityMessages.DeviceRequired)
            .SetValidator(new RegisterDeviceInputValidator()!);
    }
}

/// <summary>
///     The User's answer (UC-11 steps 4–5): approved or declined, and with an approval the sealed keys, each a content key
///     identifier or none, and a sealed box of a size the server keeps.
/// </summary>
public class ApprovePairingCommandValidator : AbstractValidator<ApprovePairingCommand>
{
    public ApprovePairingCommandValidator()
    {
        RuleFor(x => x.Approved).NotNull().WithMessage(PairingMessages.ApprovalRequired);

        RuleFor(x => x.SealedKeys)
            .Must(keys => keys is { Count: > 0 and <= Pairing.MaximumProjects } && keys.All(key => TryRead(key, out _)))
            .When(x => x.Approved == true)
            .WithMessage(PairingMessages.SealedKeysInvalid);
    }

    /// <summary>The sealed key <paramref name="input" /> holds, when its identifier and its bytes are ones the server keeps.</summary>
    public static bool TryRead(SealedKeyInput? input, out SealedKey key)
    {
        key = new SealedKey(null, []);

        if (input is null)
        {
            return false;
        }

        Guid? contentKeyId = null;

        if (input.ContentKeyId is not null)
        {
            if (!Guid.TryParseExact(input.ContentKeyId, "D", out var id))
            {
                return false;
            }

            contentKeyId = id;
        }

        if (string.IsNullOrEmpty(input.SealedKey) || input.SealedKey.Length > (SealedKey.MaximumLength + 2) / 3 * 4)
        {
            return false;
        }

        var buffer = new byte[SealedKey.MaximumLength + 3];

        if (!Convert.TryFromBase64String(input.SealedKey, buffer, out var written))
        {
            return false;
        }

        key = new SealedKey(contentKeyId, buffer[..written]);

        return key.IsWithinBounds;
    }
}
