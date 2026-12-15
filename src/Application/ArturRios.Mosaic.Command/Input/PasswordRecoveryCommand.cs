using ArturRios.Mediator.Command;

namespace ArturRios.Mosaic.Command.Input;

/// <summary>
///     A Visitor asking for a link to reset their password (UC-04 steps 1–2): <c>POST /api/auth/password-recovery</c>.
///     The email is never logged (NFR-10).
/// </summary>
public class PasswordRecoveryCommand : BaseCommand
{
    public string? Email { get; set; }

    /// <summary>
    ///     Whether the server's owner asks (UC-04's precondition of UC-77): relayed to Heimdall without a scope, which
    ///     emails an administrator a link to its own reset page.
    /// </summary>
    public bool Owner { get; set; }
}
