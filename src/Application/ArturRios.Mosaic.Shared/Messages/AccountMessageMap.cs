using ArturRios.Util.Http;

namespace ArturRios.Mosaic.Shared.Messages;

/// <summary>The HTTP status each <see cref="AccountMessages" /> message answers with.</summary>
public static class AccountMessageMap
{
    public static IReadOnlyDictionary<string, int> Statuses { get; } = new Dictionary<string, int>
    {
        [AccountMessages.AccountRead] = HttpStatusCodes.Ok,
        [AccountMessages.AgentDeviceRefused] = HttpStatusCodes.Forbidden,
        [AccountMessages.AccountNotFound] = HttpStatusCodes.NotFound,
        [AccountMessages.AccountClosed] = HttpStatusCodes.Ok,
        [AccountMessages.CloseTwoFactorRequired] = HttpStatusCodes.Ok,
        [AccountMessages.AgentDeviceCannotClose] = HttpStatusCodes.Forbidden,
        [AccountMessages.ReauthenticationRequired] = HttpStatusCodes.BadRequest,
        [AccountMessages.CloseCodeRequired] = HttpStatusCodes.BadRequest,
        // A failed re-authentication is a 403, never a 401: the device's own session is fine, and a 401 would have the
        // app renew it and send the password again.
        [AccountMessages.ClosePasswordWrong] = HttpStatusCodes.Forbidden,
        [AccountMessages.CloseCodeWrong] = HttpStatusCodes.Forbidden,
        [AccountMessages.CloseChallengeExpired] = HttpStatusCodes.Forbidden,
        [AccountMessages.CloseGoogleFailed] = HttpStatusCodes.Forbidden,
        [AccountMessages.CloseWrongIdentity] = HttpStatusCodes.Forbidden,
        [AccountMessages.CloseEmailUnknown] = HttpStatusCodes.Conflict,
        [AccountMessages.CloseUnavailable] = HttpStatusCodes.ServiceUnavailable,
        [IdentityMessages.TooManyAttempts] = HttpStatusCodes.TooManyRequests
    };
}
