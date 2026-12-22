using ArturRios.Mediator.Command;

namespace ArturRios.Mosaic.Command.Input;

/// <summary>
///     A Visitor setting a new password with the token their reset link carries (UC-04 step 4):
///     <c>POST /api/auth/password-reset</c>. Neither the token nor the password is logged (NFR-10).
/// </summary>
public class ResetPasswordCommand : BaseCommand
{
    /// <summary>The token the reset link carries in its <c>token</c> query parameter.</summary>
    public string? Token { get; set; }

    public string? NewPassword { get; set; }
}
