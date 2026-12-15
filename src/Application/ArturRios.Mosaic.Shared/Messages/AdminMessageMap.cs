using ArturRios.Util.Http;

namespace ArturRios.Mosaic.Shared.Messages;

/// <summary>The HTTP status each <see cref="AdminMessages" /> message answers with.</summary>
public static class AdminMessageMap
{
    public static IReadOnlyDictionary<string, int> Statuses { get; } = new Dictionary<string, int>
    {
        [AdminMessages.Granted] = HttpStatusCodes.Ok,
        [AdminMessages.GrantRemoved] = HttpStatusCodes.Ok,
        [AdminMessages.OwnerTwoFactorRequired] = HttpStatusCodes.Ok,
        [AdminMessages.AgentDeviceCannotGrant] = HttpStatusCodes.Forbidden,
        [AdminMessages.OwnerReauthenticationRequired] = HttpStatusCodes.BadRequest,
        [AdminMessages.OwnerCodeRequired] = HttpStatusCodes.BadRequest,
        [AdminMessages.EmailRequired] = HttpStatusCodes.BadRequest,
        [AdminMessages.EmailTooLong] = HttpStatusCodes.BadRequest,
        [AdminMessages.PlanInvalid] = HttpStatusCodes.BadRequest,
        [AdminMessages.GrantEndPast] = HttpStatusCodes.BadRequest,
        // A failed re-authentication is a 403, never a 401, which would have the app renew its session and send the
        // password again.
        [AdminMessages.NotOwner] = HttpStatusCodes.Forbidden,
        [AdminMessages.OwnerPasswordWrong] = HttpStatusCodes.Forbidden,
        [AdminMessages.OwnerCodeWrong] = HttpStatusCodes.Forbidden,
        [AdminMessages.OwnerChallengeExpired] = HttpStatusCodes.Forbidden,
        [AdminMessages.AccountNotFound] = HttpStatusCodes.NotFound,
        [AdminMessages.EmailAmbiguous] = HttpStatusCodes.Conflict,
        [AdminMessages.PaidSubscriptionLive] = HttpStatusCodes.Conflict,
        [AdminMessages.NoGrant] = HttpStatusCodes.Conflict,
        [AdminMessages.PaddleUnavailable] = HttpStatusCodes.ServiceUnavailable,
        [AdminMessages.GrantUnavailable] = HttpStatusCodes.ServiceUnavailable,
        [SubscriptionMessages.PaymentsDisabled] = HttpStatusCodes.NotFound,
        [AccountMessages.AccountNotFound] = HttpStatusCodes.NotFound,
        [IdentityMessages.TooManyAttempts] = HttpStatusCodes.TooManyRequests
    };
}
