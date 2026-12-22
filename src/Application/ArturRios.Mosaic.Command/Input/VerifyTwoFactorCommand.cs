using ArturRios.Mediator.Command;

namespace ArturRios.Mosaic.Command.Input;

/// <summary>
///     The answer to a sign-in's two-factor challenge (UC-02 AF-01, FR-AC-04): <c>POST /api/auth/2fa/verify</c>. It
///     carries the device again, since the server keeps nothing of a sign-in until it completes. The challenge and
///     the codes are never logged (NFR-10).
/// </summary>
public class VerifyTwoFactorCommand : BaseCommand
{
    /// <summary>The challenge the sign-in answered with.</summary>
    public string? ChallengeToken { get; set; }

    /// <summary>The code from the authenticator app or the email; or else <see cref="RecoveryCode" />.</summary>
    public string? Code { get; set; }

    /// <summary>One of the identity's recovery codes, instead of <see cref="Code" />.</summary>
    public string? RecoveryCode { get; set; }

    /// <summary>The device signing in, as <see cref="SignInCommand.Device" />.</summary>
    public RegisterDeviceInput? Device { get; set; }

    /// <summary>Whether the challenge is the owner's sign-in's, as <see cref="SignInCommand.Owner" />.</summary>
    public bool Owner { get; set; }
}
