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
        [IdentityMessages.TooManyAttempts] = HttpStatusCodes.TooManyRequests
    };
}
