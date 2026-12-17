namespace ArturRios.Mosaic.Shared.Messages;

/// <summary>The messages of the sync endpoints (System Requirements Document §5.5), in Mosaic's words.</summary>
public static class ItemMessages
{
    // UC-15: uploading a revision (FR-SY-01, FR-SY-02, FR-SY-13, FR-SY-14, FR-SY-22, FR-BL-02).
    public const string RevisionStored = "The revision is stored.";
    public const string RevisionStale =
        "The item changed since this change was based on it. Merge it with the current revision and upload again.";
    public const string ItemTooLarge = "The item is larger than the item limit.";
    public const string QuotaExceeded = "The upload would take the account past its storage quota.";
    public const string SubscriptionRequired =
        "Syncing through this server needs an active subscription. Changes stay on your devices.";
    public const string PaymentOverdue =
        "A payment of the subscription is overdue: pay it in the customer area to sync again. Changes stay on your devices.";
    public const string AgentDeviceOutsideProjects = "An agent device changes only its projects' items.";
    public const string AgentDeviceCannotDelete = "An agent device cannot delete items or take them out of the Trash.";
    public const string ContentKeyUnknown = "The vault has no such content key.";
    public const string ItemIdRequired = "Name the item by its identifier.";
    public const string ContentKeyRequired = "Name the content key the item is encrypted with.";
    public const string BaseRevisionInvalid = "A base revision is a revision number, 1 or more.";
    public const string SignatureInvalid = "A revision's signature is an Ed25519 signature, 64 bytes in base64.";
    public const string ContentRequired = "Send the item's encrypted content.";
    public const string TrashedAtInvalid = "When the item was put in the Trash is a date and time with its offset.";
    public const string UploadUnavailable = "The revision cannot be stored right now. Nothing changed. Try again later.";
    public const string ItemDeleted = "The item was deleted permanently: it cannot change any more.";

    // UC-15: reading the change feed and downloading items (FR-SY-09, FR-SY-11, FR-SY-21, FR-SY-22).
    public const string ChangesRead = "Here are the items changed since that revision.";
    public const string SinceInvalid = "Ask for changes since a revision number, 0 or more.";
    public const string LimitInvalid = "Ask for 1 to 1000 changes at a time.";
    public const string ItemRead = "Here is the item's current revision.";
    public const string ItemNotFound = "The vault has no such item.";
    public const string AgentDeviceCannotRead = "An agent device receives only its projects' items.";
    public const string ContentUnavailable = "The item's content cannot be read right now. Try again later.";

    // UC-52: deleting an item permanently (FR-TR-04, FR-SY-22).
    public const string ItemDeletedPermanently = "The item is deleted permanently.";
    public const string ItemNotInTrash =
        "Only an item in the Trash is deleted permanently, and this one is not: it was restored, perhaps on another device.";
    public const string DeletionUnavailable = "The item cannot be deleted right now. Nothing changed. Try again later.";
}
