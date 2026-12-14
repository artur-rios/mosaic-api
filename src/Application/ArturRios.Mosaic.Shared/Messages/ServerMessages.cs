namespace ArturRios.Mosaic.Shared.Messages;

/// <summary>The messages of <c>GET /api/server</c> (System Requirements Document §5.7), in Mosaic's words.</summary>
public static class ServerMessages
{
    // UC-71: reading the plans (FR-BL-01, FR-BL-14).
    public const string ServerRead = "Here is whether this server takes payments, and its plans or its limits.";
}
