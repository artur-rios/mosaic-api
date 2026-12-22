using ArturRios.Util.Http;

namespace ArturRios.Mosaic.Shared.Messages;

/// <summary>The HTTP status each <see cref="PairingMessages" /> message answers with.</summary>
/// <remarks>
///     Every refusal of a code, a secret or a claim token that names no pairing in use is the same 404, whether or not
///     such a pairing ever existed (UC-11 AF-02). A pairing found but expired or declined is gone (410): only its own code
///     or token finds it.
/// </remarks>
public static class PairingMessageMap
{
    /// <summary>A pairing found, but expired or declined: gone for good.</summary>
    public const int Gone = 410;

    public static IReadOnlyDictionary<string, int> Statuses { get; } = new Dictionary<string, int>
    {
        [PairingMessages.PairingOpened] = HttpStatusCodes.Created,
        [PairingMessages.AgentDeviceCannotPair] = HttpStatusCodes.Forbidden,
        [PairingMessages.DeviceKindInvalid] = HttpStatusCodes.BadRequest,
        [PairingMessages.ProjectsRequired] = HttpStatusCodes.BadRequest,
        [PairingMessages.FullDeviceTakesNoProjects] = HttpStatusCodes.BadRequest,
        [PairingMessages.TooManyProjects] = HttpStatusCodes.BadRequest,
        [PairingMessages.ProjectUnknown] = HttpStatusCodes.BadRequest,
        [PairingMessages.PairingUnavailable] = HttpStatusCodes.ServiceUnavailable,
        [PairingMessages.PairingSecretRequired] = HttpStatusCodes.BadRequest,
        [PairingMessages.PairingCodeInvalid] = HttpStatusCodes.BadRequest,
        [PairingMessages.PairingNotFound] = HttpStatusCodes.NotFound,
        [PairingMessages.PairingExpired] = Gone,
        [PairingMessages.PairingAlreadyRequested] = HttpStatusCodes.Conflict,
        [PairingMessages.AgentDeviceMustBeCli] = HttpStatusCodes.BadRequest,
        [PairingMessages.PairingRequested] = HttpStatusCodes.Ok,
        [PairingMessages.PairingRead] = HttpStatusCodes.Ok,
        [PairingMessages.PairingNotRequested] = HttpStatusCodes.Conflict,
        [PairingMessages.PairingFinished] = HttpStatusCodes.Conflict,
        [PairingMessages.ApprovalRequired] = HttpStatusCodes.BadRequest,
        [PairingMessages.SealedKeysInvalid] = HttpStatusCodes.BadRequest,
        [PairingMessages.PairingApproved] = HttpStatusCodes.Ok,
        [PairingMessages.PairingClosed] = HttpStatusCodes.Ok,
        [PairingMessages.ClaimRequired] = HttpStatusCodes.BadRequest,
        [PairingMessages.PairingWaiting] = HttpStatusCodes.Accepted,
        [PairingMessages.PairingDeclined] = Gone,
        [PairingMessages.PairingClaimed] = HttpStatusCodes.Ok,
        [IdentityMessages.DeviceRequired] = HttpStatusCodes.BadRequest,
        [IdentityMessages.DeviceNameTooLong] = HttpStatusCodes.BadRequest,
        [IdentityMessages.DevicePlatformInvalid] = HttpStatusCodes.BadRequest,
        [IdentityMessages.DeviceClientInvalid] = HttpStatusCodes.BadRequest,
        [IdentityMessages.EncryptionKeyInvalid] = HttpStatusCodes.BadRequest,
        [IdentityMessages.SigningKeyInvalid] = HttpStatusCodes.BadRequest,
        [IdentityMessages.TooManyAttempts] = HttpStatusCodes.TooManyRequests,
        [VaultMessages.VaultNotFound] = HttpStatusCodes.NotFound,
        [AccountMessages.AccountNotFound] = HttpStatusCodes.NotFound
    };
}
