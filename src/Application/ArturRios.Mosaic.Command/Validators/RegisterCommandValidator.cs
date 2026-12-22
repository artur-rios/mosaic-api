using System.Net.Mail;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Messages;
using FluentValidation;

namespace ArturRios.Mosaic.Command.Validators;

/// <summary>
///     The fields of a registration (UC-01 AF-02), held to the rules Heimdall holds a new identity to, so a
///     registration Heimdall would refuse is answered in Mosaic's words without asking it; and the device's.
/// </summary>
public class RegisterCommandValidator : AbstractValidator<RegisterCommand>
{
    /// <summary>The longest invitation code passed on: Heimdall's codes are much shorter.</summary>
    public const int MaximumCodeLength = 64;

    public const int MaximumNameLength = 200;
    public const int MaximumEmailLength = 256;
    public const int MinimumPasswordLength = 8;

    public RegisterCommandValidator()
    {
        RuleFor(x => x.InvitationCode)
            .Must(code => code?.Trim() is { Length: > 0 and <= MaximumCodeLength })
            .WithMessage(IdentityMessages.InvitationUnusable);

        RuleFor(x => x.Name)
            .Cascade(CascadeMode.Stop)
            .Must(name => !string.IsNullOrWhiteSpace(name)).WithMessage(IdentityMessages.NameRequired)
            .Must(name => name!.Trim().Length <= MaximumNameLength).WithMessage(IdentityMessages.NameTooLong);

        RuleFor(x => x.Email)
            .Cascade(CascadeMode.Stop)
            .Must(email => !string.IsNullOrWhiteSpace(email)).WithMessage(IdentityMessages.EmailRequired)
            .Must(email => email!.Trim().Length <= MaximumEmailLength).WithMessage(IdentityMessages.EmailTooLong)
            .Must(email => IsDeliverable(email!.Trim())).WithMessage(IdentityMessages.EmailInvalid);

        RuleFor(x => x.Password)
            .Cascade(CascadeMode.Stop)
            .Must(password => !string.IsNullOrEmpty(password)).WithMessage(IdentityMessages.PasswordRequired)
            .Must(password => password!.Length >= MinimumPasswordLength).WithMessage(IdentityMessages.PasswordTooShort);

        RuleFor(x => x.Device)
            .NotNull().WithMessage(IdentityMessages.DeviceRequired)
            .SetValidator(new RegisterDeviceInputValidator()!);
    }

    /// <summary>
    ///     Heimdall's rule for an address mail can be delivered to: a plain mailbox, no display name or quotes,
    ///     and a domain name with a dot that is neither an address literal nor ends in a dot.
    /// </summary>
    public static bool IsDeliverable(string email)
    {
        if (email.Contains('"') || !MailAddress.TryCreate(email, out var address) || address.Address != email)
        {
            return false;
        }

        var host = address.Host;

        return host.Contains('.') && !host.EndsWith('.') && !host.StartsWith('[');
    }
}

/// <summary>The device signing in with a registration (FR-AC-09).</summary>
public class RegisterDeviceInputValidator : AbstractValidator<RegisterDeviceInput>
{
    public RegisterDeviceInputValidator()
    {
        RuleFor(x => x.Name)
            .Must(name => (name?.Trim().Length ?? 0) <= DeviceRegistration.MaximumNameLength)
            .WithMessage(IdentityMessages.DeviceNameTooLong);

        RuleFor(x => x.Platform)
            .Must(platform => TryParse<DevicePlatform>(platform, out _))
            .WithMessage(IdentityMessages.DevicePlatformInvalid);

        RuleFor(x => x.Client)
            .Must(client => TryParse<DeviceClient>(client, out _))
            .WithMessage(IdentityMessages.DeviceClientInvalid);

        RuleFor(x => x.EncryptionPublicKey)
            .Must(key => TryDecodeKey(key, out _))
            .WithMessage(IdentityMessages.EncryptionKeyInvalid);

        RuleFor(x => x.SigningPublicKey)
            .Must(key => TryDecodeKey(key, out _))
            .WithMessage(IdentityMessages.SigningKeyInvalid);
    }

    /// <summary>An enum value by its exact name: numbers and other casings are not names.</summary>
    public static bool TryParse<TEnum>(string? text, out TEnum value) where TEnum : struct, Enum
    {
        value = default;

        return text is not null
               && Enum.GetNames<TEnum>().Contains(text, StringComparer.Ordinal)
               && Enum.TryParse(text, ignoreCase: false, out value);
    }

    /// <summary>A public key: base64 of exactly <see cref="DeviceRegistration.PublicKeyLength" /> bytes.</summary>
    public static bool TryDecodeKey(string? text, out byte[] key)
    {
        key = [];

        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        var buffer = new byte[DeviceRegistration.PublicKeyLength + 3];

        if (!Convert.TryFromBase64String(text, buffer, out var written) || written != DeviceRegistration.PublicKeyLength)
        {
            return false;
        }

        key = buffer[..written];

        return true;
    }
}
