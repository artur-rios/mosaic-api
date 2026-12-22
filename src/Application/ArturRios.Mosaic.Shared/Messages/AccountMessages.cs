namespace ArturRios.Mosaic.Shared.Messages;

/// <summary>The messages of the account endpoints (System Requirements Document §5.2), in Mosaic's words.</summary>
public static class AccountMessages
{
    // UC-07: viewing the account (FR-AC-14).
    public const string AccountRead = "Here are the account's details.";
    public const string AgentDeviceRefused = "An agent device cannot read the account. Use a full device.";
    public const string AccountNotFound = "This account no longer exists.";

    // UC-08: closing the account (FR-AC-15, FR-AC-17). Every refusal says that nothing was deleted (AF-01, AF-03).
    public const string AccountClosed = "The account is closed: everything Mosaic's server kept for it is deleted.";
    public const string CloseTwoFactorRequired =
        "Enter the code from your authenticator app or your email, or one of your recovery codes, to close the account.";
    public const string AgentDeviceCannotClose = "An agent device cannot close the account. Use a full device.";
    public const string ReauthenticationRequired =
        "Enter your password, or sign in with Google, to close the account.";
    public const string CloseCodeRequired = "Enter the code, or one of your recovery codes, to close the account.";
    public const string ClosePasswordWrong = "The password is wrong. Nothing was deleted.";
    public const string CloseCodeWrong = "The code is wrong or was already used. Nothing was deleted.";
    public const string CloseChallengeExpired =
        "This confirmation has expired. Enter your password again. Nothing was deleted.";
    public const string CloseGoogleFailed = "Google sign-in did not work. Try again. Nothing was deleted.";
    public const string CloseWrongIdentity =
        "That is not the identity this account belongs to. Nothing was deleted.";
    public const string CloseEmailUnknown =
        "Mosaic does not know this account's email yet. Sign in again, then close the account. Nothing was deleted.";
    public const string CloseUnavailable =
        "The account cannot be closed right now. Nothing was deleted. Try again later.";
}
