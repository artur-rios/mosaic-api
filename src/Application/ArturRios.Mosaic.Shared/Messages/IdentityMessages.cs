namespace ArturRios.Mosaic.Shared.Messages;

/// <summary>
///     The messages of the identity endpoints (System Requirements Document §5.1), in Mosaic's words. Heimdall's own
///     text is never passed on (FR-AC-17): its answers are translated into these, or into
///     <see cref="RegistrationUnavailable" />.
/// </summary>
public static class IdentityMessages
{
    // UC-01: the invitation check (FR-AC-02).
    public const string InvitationChecked = "The invitation was checked.";
    public const string InvitationCheckUnavailable = "Invitations cannot be checked right now. Try again later.";

    // UC-01: registering (FR-AC-01, FR-AC-08, FR-AC-09).
    public const string Registered = "Your account is ready, and this device is signed in.";
    public const string InvitationUnusable = "This invitation cannot be used.";
    public const string AlreadyRegistered = "This email already has a Mosaic account. Sign in instead.";
    public const string RegistrationUnavailable = "Registration is unavailable right now. Try again later.";

    // UC-01 AF-02: the fields, under the rules Heimdall holds a new identity to.
    public const string NameRequired = "Enter your name.";
    public const string NameTooLong = "Your name can have at most 200 characters.";
    public const string EmailRequired = "Enter your email address.";
    public const string EmailInvalid = "Enter a valid email address.";
    public const string EmailTooLong = "Your email address can have at most 256 characters.";
    public const string PasswordRequired = "Enter a password.";
    public const string PasswordTooShort = "Your password needs at least 8 characters.";

    // UC-02: signing in with a password (FR-AC-03, FR-AC-08, FR-AC-09). A lockout reads as wrong credentials, as
    // Heimdall answers it (FR-AU-09 there), and so does an identity of another scope (AF-04).
    public const string SignedIn = "This device is signed in.";
    public const string CredentialsWrong = "The email or password is wrong.";
    public const string SignInUnavailable = "Sign-in is unavailable right now. Try again later.";

    // UC-02 AF-01 and AF-05: the two-factor challenge (FR-AC-04).
    public const string TwoFactorRequired =
        "Enter the code from your authenticator app or your email, or one of your recovery codes.";
    public const string CodeRequired = "Enter the code, or one of your recovery codes.";
    public const string CodeWrong = "The code is wrong or was already used.";
    public const string ChallengeExpired = "This sign-in has expired. Sign in again.";
    public const string CodeResent = "If this sign-in is still waiting for a code, a new one is on its way to your email.";

    // The device signing in with the registration or the sign-in (FR-AC-09).
    public const string DeviceRequired = "The device signing in is missing.";
    public const string DeviceNameTooLong = "The device's name can have at most 100 characters.";
    public const string DevicePlatformInvalid = "The device's platform must be Android, Linux, Windows or Web.";
    public const string DeviceClientInvalid = "The device's client must be App or Cli.";
    public const string EncryptionKeyInvalid = "The device's encryption key must be a 32-byte X25519 public key in base64.";
    public const string SigningKeyInvalid = "The device's signing key must be a 32-byte Ed25519 public key in base64.";

    // UC-01 AF-05, UC-02 AF-07, and every anonymous identity endpoint.
    public const string TooManyAttempts = "Too many attempts. Wait a moment and try again.";
}
