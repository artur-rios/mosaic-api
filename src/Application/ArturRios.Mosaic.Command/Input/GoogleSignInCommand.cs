using ArturRios.Mediator.Command;

namespace ArturRios.Mosaic.Command.Input;

/// <summary>
///     A Visitor signing a device in, or registering with an invitation, through Google Sign-In (UC-03 steps 2–4):
///     <c>POST /api/auth/google</c>. The app obtains a fresh Google ID token for every attempt, since Heimdall accepts
///     each once. The token, the nonce and the code are never logged (NFR-10).
/// </summary>
public class GoogleSignInCommand : BaseCommand
{
    /// <summary>The Google ID token the app obtained; Heimdall verifies it.</summary>
    public string? IdToken { get; set; }

    /// <summary>The nonce the app asked Google for the token with, which Heimdall checks the token against.</summary>
    public string? Nonce { get; set; }

    /// <summary>The invitation code, when the Visitor came through an invitation link; used on the identity's first sign-in.</summary>
    public string? InvitationCode { get; set; }

    /// <summary>The device signing in (FR-AC-09), as <see cref="SignInCommand.Device" />.</summary>
    public RegisterDeviceInput? Device { get; set; }

    /// <summary>Refused when set: the server's owner signs in with their email and password, never through Google.</summary>
    public bool Owner { get; set; }
}
