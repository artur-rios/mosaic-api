namespace ArturRios.Mosaic.Shared.Messages;

/// <summary>The messages of the account endpoints (System Requirements Document §5.2), in Mosaic's words.</summary>
public static class AccountMessages
{
    // UC-07: viewing the account (FR-AC-14).
    public const string AccountRead = "Here are the account's details.";
    public const string AgentDeviceRefused = "An agent device cannot read the account. Use a full device.";
    public const string AccountNotFound = "This account no longer exists.";
}
