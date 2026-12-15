namespace ArturRios.Mosaic.Shared.Messages;

/// <summary>
///     What the Owner's grants answer (UC-77, FR-BL-11): granting an account a plan, removing a grant, and the
///     re-authentication each asks for.
/// </summary>
public static class AdminMessages
{
    public const string Granted = "The plan was granted.";
    public const string GrantRemoved = "The grant was removed: the account's subscription ended.";

    public const string OwnerTwoFactorRequired =
        "Your account asks for a second factor: send the code from your authenticator app or email, or a recovery code.";

    public const string AgentDeviceCannotGrant = "An agent device cannot grant plans. Use a full device.";
    public const string OwnerReauthenticationRequired = "Enter the owner's password, or the code of its challenge.";
    public const string OwnerCodeRequired = "Enter the code, or one of your recovery codes.";
    public const string EmailRequired = "Enter the email of the account to grant a plan to.";
    public const string EmailTooLong = "The email can have at most 256 characters.";
    public const string PlanInvalid = "The plan is not one this server sells.";
    public const string GrantEndPast = "The grant's end must be in the future.";

    // A failed re-authentication is a 403, never a 401: the device's own session is fine.
    public const string NotOwner = "Only the server's owner grants plans. Nothing changed.";
    public const string OwnerPasswordWrong = "The password is wrong. Nothing changed.";
    public const string OwnerCodeWrong = "The code is wrong or was already used. Nothing changed.";
    public const string OwnerChallengeExpired = "This confirmation has expired: send the password again. Nothing changed.";

    public const string AccountNotFound = "No account has this email.";

    public const string EmailAmbiguous =
        "More than one account has this email: the account must sign in again to bring it up to date.";

    public const string PaidSubscriptionLive =
        "The account pays for a plan through Paddle: it must be cancelled, and its period paid end, before a plan can be granted.";

    public const string NoGrant = "The account has no grant to remove.";

    public const string PaddleUnavailable =
        "Paddle cannot be reached to stop billing the account's ended subscription. Nothing was granted. Try again later.";

    public const string GrantUnavailable = "Plans cannot be granted right now. Nothing changed. Try again later.";
}
