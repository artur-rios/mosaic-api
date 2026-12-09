using ArturRios.Util.Http;

namespace ArturRios.Mosaic.Shared.Messages;

/// <summary>The HTTP status each <see cref="VaultMessages" /> message answers with.</summary>
public static class VaultMessageMap
{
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
        [VaultMessages.VaultRead] = HttpStatusCodes.Ok,
        [VaultMessages.VaultNotFound] = HttpStatusCodes.NotFound,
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
        [IdentityMessages.TooManyAttempts] = HttpStatusCodes.TooManyRequests,
        [AccountMessages.AccountNotFound] = HttpStatusCodes.NotFound
    };
}
