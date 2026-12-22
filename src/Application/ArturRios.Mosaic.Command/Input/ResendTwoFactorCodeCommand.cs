using ArturRios.Mediator.Command;

namespace ArturRios.Mosaic.Command.Input;

/// <summary>
///     Asks for a new email code for a sign-in's challenge (UC-02 AF-01, FR-AC-04):
///     <c>POST /api/auth/2fa/challenge/resend</c>. The challenge is never logged (NFR-10).
/// </summary>
public class ResendTwoFactorCodeCommand : BaseCommand
{
    public string? ChallengeToken { get; set; }
}
