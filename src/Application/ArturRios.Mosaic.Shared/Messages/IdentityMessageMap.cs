using ArturRios.Util.Http;

namespace ArturRios.Mosaic.Shared.Messages;

/// <summary>The HTTP status each <see cref="IdentityMessages" /> message answers with; a field error is a 400.</summary>
public static class IdentityMessageMap
{
    public static IReadOnlyDictionary<string, int> Statuses { get; } = new Dictionary<string, int>
    {
        [IdentityMessages.InvitationChecked] = HttpStatusCodes.Ok,
        [IdentityMessages.InvitationCheckUnavailable] = HttpStatusCodes.ServiceUnavailable,
        [IdentityMessages.Registered] = HttpStatusCodes.Created,
        [IdentityMessages.InvitationUnusable] = HttpStatusCodes.BadRequest,
        [IdentityMessages.AlreadyRegistered] = HttpStatusCodes.Conflict,
        [IdentityMessages.RegistrationUnavailable] = HttpStatusCodes.ServiceUnavailable,
        [IdentityMessages.SignedIn] = HttpStatusCodes.Ok,
        [IdentityMessages.TwoFactorRequired] = HttpStatusCodes.Ok,
        [IdentityMessages.CredentialsWrong] = HttpStatusCodes.Unauthorized,
        [IdentityMessages.SignInUnavailable] = HttpStatusCodes.ServiceUnavailable,
        [IdentityMessages.CodeRequired] = HttpStatusCodes.BadRequest,
        [IdentityMessages.CodeWrong] = HttpStatusCodes.Unauthorized,
        [IdentityMessages.ChallengeExpired] = HttpStatusCodes.Unauthorized,
        [IdentityMessages.CodeResent] = HttpStatusCodes.Ok,
        [IdentityMessages.GoogleSignInFailed] = HttpStatusCodes.Unauthorized,
        [IdentityMessages.InviteOnly] = HttpStatusCodes.Forbidden,
        [IdentityMessages.GoogleEmailHasPassword] = HttpStatusCodes.Conflict,
        [IdentityMessages.GoogleEmailUnverified] = HttpStatusCodes.Forbidden,
        [IdentityMessages.PasswordResetRequested] = HttpStatusCodes.Ok,
        [IdentityMessages.OwnerPasswordResetRequested] = HttpStatusCodes.Ok,
        [IdentityMessages.OwnerSignsInWithPassword] = HttpStatusCodes.BadRequest,
        [IdentityMessages.PasswordChanged] = HttpStatusCodes.Ok,
        [IdentityMessages.ResetLinkUnusable] = HttpStatusCodes.BadRequest,
        [IdentityMessages.PasswordResetUnavailable] = HttpStatusCodes.ServiceUnavailable,
        [IdentityMessages.SessionRenewed] = HttpStatusCodes.Ok,
        [IdentityMessages.SessionEnded] = HttpStatusCodes.Unauthorized,
        [IdentityMessages.RenewalUnavailable] = HttpStatusCodes.ServiceUnavailable,
        [IdentityMessages.SignedOut] = HttpStatusCodes.Ok,
        [IdentityMessages.SignOutUnavailable] = HttpStatusCodes.ServiceUnavailable,
        [IdentityMessages.TooManyAttempts] = HttpStatusCodes.TooManyRequests
    };
}
