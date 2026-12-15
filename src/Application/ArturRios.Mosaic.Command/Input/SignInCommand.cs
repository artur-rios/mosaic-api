using ArturRios.Mediator.Command;

namespace ArturRios.Mosaic.Command.Input;

/// <summary>
///     A Visitor signing a device in with their email and password (UC-02 steps 1–3): <c>POST /api/auth/login</c>.
///     The password and the email are never logged (NFR-10).
/// </summary>
public class SignInCommand : BaseCommand
{
    public string? Email { get; set; }

    public string? Password { get; set; }

    /// <summary>
    ///     Whether the server's owner signs in (UC-77's precondition): an explicit choice, relayed to Heimdall without a
    ///     scope, and accepted only for a Scope Admin of Mosaic's scope. Never tried when a User's sign-in fails.
    /// </summary>
    public bool Owner { get; set; }

    /// <summary>The device signing in (FR-AC-09): always a full device, since agent devices join by pairing.</summary>
    public RegisterDeviceInput? Device { get; set; }
}
