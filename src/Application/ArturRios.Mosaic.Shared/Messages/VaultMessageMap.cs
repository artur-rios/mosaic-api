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
        [VaultMessages.VaultUnavailable] = HttpStatusCodes.ServiceUnavailable,
        [AccountMessages.AccountNotFound] = HttpStatusCodes.NotFound
    };
}
