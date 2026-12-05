namespace ArturRios.Mosaic.WebApi.Controllers;

/// <summary>
///     The headers an item's revision travels with (System Requirements Document §5.5, UC-15): its content is the body,
///     encrypted, and what the server and the other devices need to know of it is here. The web version reads them across
///     origins, so the CORS policy exposes them.
/// </summary>
public static class ItemHeaders
{
    /// <summary>The revision the change was based on; absent for a new item.</summary>
    public const string BaseRevision = "Mosaic-Base-Revision";

    /// <summary>The content key the item is encrypted with.</summary>
    public const string ContentKey = "Mosaic-Content-Key";

    /// <summary>The signing device's Ed25519 signature, in base64 (FR-SY-20).</summary>
    public const string Signature = "Mosaic-Signature";

    /// <summary>When the item was put in the Trash, as ISO 8601 with its offset; absent when it is not there.</summary>
    public const string TrashedAt = "Mosaic-Trashed-At";

    /// <summary>The revision served.</summary>
    public const string Revision = "Mosaic-Revision";

    /// <summary>The device that signed the revision served.</summary>
    public const string Device = "Mosaic-Device";

    /// <summary>Every header a response may carry, for the CORS policy to expose.</summary>
    public static readonly string[] Exposed = [Revision, BaseRevision, ContentKey, Device, Signature, TrashedAt];
}
