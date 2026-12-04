using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Shared.Messages;
using FluentValidation;

namespace ArturRios.Mosaic.Command.Validators;

/// <summary>
///     A new password sent with a reset link's token (UC-04 step 4). A token that is missing, or longer than any
///     Heimdall issues, is a link that no longer works (AF-01), and then the password is not judged; otherwise the new
///     password is held to Heimdall's rules for a reset (AF-02): present, and at least 8 characters.
/// </summary>
public class ResetPasswordCommandValidator : AbstractValidator<ResetPasswordCommand>
{
    /// <summary>The longest token passed on: Heimdall's reset tokens have 48 characters.</summary>
    public const int MaximumTokenLength = 512;

    public ResetPasswordCommandValidator()
    {
        RuleFor(x => x.Token)
            .Must(IsToken).WithMessage(IdentityMessages.ResetLinkUnusable);

        RuleFor(x => x.NewPassword)
            .Cascade(CascadeMode.Stop)
            .Must(password => !string.IsNullOrWhiteSpace(password)).WithMessage(IdentityMessages.PasswordRequired)
            .Must(password => password!.Length >= RegisterCommandValidator.MinimumPasswordLength)
            .WithMessage(IdentityMessages.PasswordTooShort)
            .When(x => IsToken(x.Token));
    }

    /// <summary>Whether <paramref name="token" /> could be a reset token Heimdall issued.</summary>
    public static bool IsToken(string? token) => token?.Trim() is { Length: > 0 and <= MaximumTokenLength };
}
