using ArturRios.Mosaic.Shared.Messages;

namespace ArturRios.Mosaic.Shared.Billing;

/// <summary>Why the Owner's grant or its removal is refused (UC-77), with the code the apps name it by.</summary>
/// <param name="Message">The refusal, one of <see cref="AdminMessages" />.</param>
/// <param name="Code">The refusal as the apps name it, such as <c>not-owner</c>.</param>
public sealed record GrantRefusal(string Message, string Code)
{
    public static readonly GrantRefusal PaymentsDisabled = new(SubscriptionMessages.PaymentsDisabled, "payments-disabled");
    public static readonly GrantRefusal AgentDevice = new(AdminMessages.AgentDeviceCannotGrant, "agent-device-refused");
    public static readonly GrantRefusal NotOwner = new(AdminMessages.NotOwner, "not-owner");
    public static readonly GrantRefusal PasswordWrong = new(AdminMessages.OwnerPasswordWrong, "credentials-wrong");
    public static readonly GrantRefusal CodeWrong = new(AdminMessages.OwnerCodeWrong, "code-wrong");
    public static readonly GrantRefusal ChallengeExpired = new(AdminMessages.OwnerChallengeExpired, "challenge-expired");
    public static readonly GrantRefusal AccountNotFound = new(AdminMessages.AccountNotFound, "account-not-found");
    public static readonly GrantRefusal EmailAmbiguous = new(AdminMessages.EmailAmbiguous, "email-ambiguous");
    public static readonly GrantRefusal PaidSubscriptionLive = new(AdminMessages.PaidSubscriptionLive, "paid-subscription-live");
    public static readonly GrantRefusal NoGrant = new(AdminMessages.NoGrant, "no-grant");
    public static readonly GrantRefusal PaddleUnavailable = new(AdminMessages.PaddleUnavailable, "paddle-unavailable");
    public static readonly GrantRefusal Unavailable = new(AdminMessages.GrantUnavailable, "grant-unavailable");
    public static readonly GrantRefusal TooManyAttempts = new(IdentityMessages.TooManyAttempts, "too-many-attempts");

    /// <summary>The refusal of an input the validator refused with <paramref name="message" />.</summary>
    public static GrantRefusal Invalid(string message) => new(message, message switch
    {
        AdminMessages.PlanInvalid => "plan-invalid",
        AdminMessages.GrantEndPast => "grant-end-past",
        AdminMessages.EmailRequired or AdminMessages.EmailTooLong => "email-invalid",
        _ => "reauthentication-invalid"
    });
}
