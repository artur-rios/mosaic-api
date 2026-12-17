using ArturRios.Util.Http;

namespace ArturRios.Mosaic.Shared.Messages;

/// <summary>The HTTP status each <see cref="VaultMessages" /> message answers with.</summary>
public static class VaultMessageMap
{
    /// <summary>
    ///     410: the vault was moved to another remote (UC-55 step 5), so it changes here no more; or deleted after its
    ///     subscription ended (UC-76 step 3), until a device uploads it again.
    /// </summary>
    public const int Gone = 410;

    public static IReadOnlyDictionary<string, int> Statuses { get; } = new Dictionary<string, int>
    {
        [VaultMessages.VaultCreated] = HttpStatusCodes.Created,
        [VaultMessages.AgentDeviceCannotCreate] = HttpStatusCodes.Forbidden,
        [VaultMessages.VaultExists] = HttpStatusCodes.Conflict,
        [VaultMessages.EnvelopesRequired] = HttpStatusCodes.BadRequest,
        [VaultMessages.EnvelopeInvalid] = HttpStatusCodes.BadRequest,
        [VaultMessages.ContentKeysRequired] = HttpStatusCodes.BadRequest,
        [VaultMessages.TooManyContentKeys] = HttpStatusCodes.BadRequest,
        [VaultMessages.ContentKeyInvalid] = HttpStatusCodes.BadRequest,
        [VaultMessages.ContentKeyRepeated] = HttpStatusCodes.BadRequest,
        [VaultMessages.PersonalKeyRequired] = HttpStatusCodes.BadRequest,
        [VaultMessages.VaultUnavailable] = HttpStatusCodes.ServiceUnavailable,
        [VaultMessages.FormerDeviceInvalid] = HttpStatusCodes.BadRequest,
        [VaultMessages.FormerDeviceRepeated] = HttpStatusCodes.BadRequest,
        [VaultMessages.TooManyFormerDevices] = HttpStatusCodes.BadRequest,
        [VaultMessages.FormerDeviceIsListed] = HttpStatusCodes.BadRequest,
        [VaultMessages.VaultRead] = HttpStatusCodes.Ok,
        [VaultMessages.VaultNotFound] = HttpStatusCodes.NotFound,
        [VaultMessages.VaultDeleted] = Gone,
        [VaultMessages.VaultKeyVersionInvalid] = HttpStatusCodes.BadRequest,
        [VaultMessages.SubscriptionRequiredToUpload] = ItemMessageMap.PaymentRequired,
        [VaultMessages.PaymentOverdueToUpload] = ItemMessageMap.PaymentRequired,
        [VaultMessages.AgentDeviceCannotReadVault] = HttpStatusCodes.Forbidden,
        [VaultMessages.ContentKeysRead] = HttpStatusCodes.Ok,
        [VaultMessages.PassphraseEnvelopeReplaced] = HttpStatusCodes.Ok,
        [VaultMessages.AgentDeviceCannotChangePassphrase] = HttpStatusCodes.Forbidden,
        [VaultMessages.PassphraseEnvelopeRequired] = HttpStatusCodes.BadRequest,
        [VaultMessages.ReplacedKeyInvalid] = HttpStatusCodes.BadRequest,
        [VaultMessages.PassphraseEnvelopeChanged] = HttpStatusCodes.Conflict,
        [VaultMessages.PassphraseChangeUnavailable] = HttpStatusCodes.ServiceUnavailable,
        [VaultMessages.ContentKeyCreated] = HttpStatusCodes.Created,
        [VaultMessages.ContentKeyAlreadyStored] = HttpStatusCodes.Ok,
        [VaultMessages.AgentDeviceCannotCreateKey] = HttpStatusCodes.Forbidden,
        [VaultMessages.ProjectKeyOnly] = HttpStatusCodes.BadRequest,
        [VaultMessages.ContentKeyTaken] = HttpStatusCodes.Conflict,
        [VaultMessages.ContentKeyUnavailable] = HttpStatusCodes.ServiceUnavailable,
        [VaultMessages.VaultMoveRecorded] = HttpStatusCodes.Ok,
        [VaultMessages.VaultMoveAlreadyRecorded] = HttpStatusCodes.Ok,
        [VaultMessages.AgentDeviceCannotMove] = HttpStatusCodes.Forbidden,
        [VaultMessages.VaultMoveTargetInvalid] = HttpStatusCodes.BadRequest,
        [VaultMessages.VaultMovedElsewhere] = HttpStatusCodes.Conflict,
        [VaultMessages.VaultMoveUnavailable] = HttpStatusCodes.ServiceUnavailable,
        [VaultMessages.VaultMoveRead] = HttpStatusCodes.Ok,
        [VaultMessages.VaultNotMoved] = HttpStatusCodes.NotFound,
        [VaultMessages.VaultMoved] = Gone,
        [VaultMessages.KeyReplacementClaimed] = HttpStatusCodes.Ok,
        [VaultMessages.KeyReplacementHeldElsewhere] = HttpStatusCodes.Conflict,
        [VaultMessages.KeyReplacementReleased] = HttpStatusCodes.Ok,
        [VaultMessages.KeyReplacementNotClaimed] = HttpStatusCodes.Conflict,
        [VaultMessages.AgentDeviceCannotReplaceKeys] = HttpStatusCodes.Forbidden,
        [VaultMessages.KeyReplacementUnavailable] = HttpStatusCodes.ServiceUnavailable,
        [VaultMessages.KeyReplacementInvalid] = HttpStatusCodes.BadRequest,
        [VaultMessages.VaultKeyReplaced] = HttpStatusCodes.Ok,
        [VaultMessages.VaultKeyAlreadyReplaced] = HttpStatusCodes.Ok,
        [VaultMessages.VaultKeyVersionChanged] = HttpStatusCodes.Conflict,
        [VaultMessages.ContentKeysChanged] = HttpStatusCodes.Conflict,
        [VaultMessages.ContentKeyNotDue] = HttpStatusCodes.Conflict,
        [VaultMessages.VaultKeyNotDue] = HttpStatusCodes.Conflict,
        [VaultMessages.SealedKeysInvalid] = HttpStatusCodes.BadRequest,
        [VaultMessages.KeysSealed] = HttpStatusCodes.Ok,
        [VaultMessages.ContentKeyRetired] = HttpStatusCodes.Ok,
        [VaultMessages.ContentKeyNotFound] = HttpStatusCodes.NotFound,
        [VaultMessages.ContentKeyNotReplaced] = HttpStatusCodes.Conflict,
        [VaultMessages.ContentKeyInUse] = HttpStatusCodes.Conflict,
        [DeviceMessages.DeviceNotFound] = HttpStatusCodes.NotFound,
        [DeviceMessages.ProjectsAdded] = HttpStatusCodes.Ok,
        [DeviceMessages.FullDeviceHasNoProjects] = HttpStatusCodes.BadRequest,
        [DeviceMessages.ProjectsUnavailable] = HttpStatusCodes.ServiceUnavailable,
        [IdentityMessages.TooManyAttempts] = HttpStatusCodes.TooManyRequests,
        [AccountMessages.AccountNotFound] = HttpStatusCodes.NotFound
    };
}
