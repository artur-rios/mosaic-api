using ArturRios.Util.Http;

namespace ArturRios.Mosaic.Shared.Messages;

/// <summary>The HTTP status each <see cref="ItemMessages" /> message answers with.</summary>
public static class ItemMessageMap
{
    /// <summary>402: the hosted server stores uploads only for an active subscription or a grant (FR-BL-02).</summary>
    public const int PaymentRequired = 402;

    /// <summary>413: the upload is larger than the item limit or the quota allows (FR-SY-13, FR-SY-14).</summary>
    public const int ContentTooLarge = 413;

    /// <summary>410: the item was deleted permanently, so no revision is stored over it (UC-52).</summary>
    public const int Gone = 410;

    public static IReadOnlyDictionary<string, int> Statuses { get; } = new Dictionary<string, int>
    {
        [ItemMessages.RevisionStored] = HttpStatusCodes.Ok,
        [ItemMessages.RevisionStale] = HttpStatusCodes.Conflict,
        [ItemMessages.ItemTooLarge] = ContentTooLarge,
        [ItemMessages.QuotaExceeded] = ContentTooLarge,
        [ItemMessages.SubscriptionRequired] = PaymentRequired,
        [ItemMessages.PaymentOverdue] = PaymentRequired,
        [ItemMessages.AgentDeviceOutsideProjects] = HttpStatusCodes.Forbidden,
        [ItemMessages.AgentDeviceCannotDelete] = HttpStatusCodes.Forbidden,
        [ItemMessages.ContentKeyUnknown] = HttpStatusCodes.BadRequest,
        [ItemMessages.ItemIdRequired] = HttpStatusCodes.BadRequest,
        [ItemMessages.ContentKeyRequired] = HttpStatusCodes.BadRequest,
        [ItemMessages.BaseRevisionInvalid] = HttpStatusCodes.BadRequest,
        [ItemMessages.SignatureInvalid] = HttpStatusCodes.BadRequest,
        [ItemMessages.ContentRequired] = HttpStatusCodes.BadRequest,
        [ItemMessages.TrashedAtInvalid] = HttpStatusCodes.BadRequest,
        [ItemMessages.UploadUnavailable] = HttpStatusCodes.ServiceUnavailable,
        [ItemMessages.ItemDeleted] = Gone,
        [VaultMessages.VaultDeleted] = Gone,
        [ItemMessages.ChangesRead] = HttpStatusCodes.Ok,
        [ItemMessages.SinceInvalid] = HttpStatusCodes.BadRequest,
        [ItemMessages.LimitInvalid] = HttpStatusCodes.BadRequest,
        [ItemMessages.ItemRead] = HttpStatusCodes.Ok,
        [ItemMessages.ItemNotFound] = HttpStatusCodes.NotFound,
        [ItemMessages.AgentDeviceCannotRead] = HttpStatusCodes.Forbidden,
        [ItemMessages.ContentUnavailable] = HttpStatusCodes.ServiceUnavailable,
        [ItemMessages.ItemDeletedPermanently] = HttpStatusCodes.Ok,
        [ItemMessages.ItemNotInTrash] = HttpStatusCodes.Conflict,
        [ItemMessages.DeletionUnavailable] = HttpStatusCodes.ServiceUnavailable,
        [AccountMessages.AccountNotFound] = HttpStatusCodes.NotFound
    };
}
