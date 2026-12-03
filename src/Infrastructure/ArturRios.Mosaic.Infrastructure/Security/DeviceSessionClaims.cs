namespace ArturRios.Mosaic.Infrastructure.Security;

/// <summary>The claims of a device session's access token, besides the registered <c>iss</c>, <c>aud</c>, <c>exp</c>.</summary>
public static class DeviceSessionClaims
{
    /// <summary>The device's public identifier.</summary>
    public const string Device = "sub";

    /// <summary>The account's public identifier.</summary>
    public const string Account = "account";

    /// <summary><c>Full</c> or <c>Agent</c>.</summary>
    public const string DeviceKind = "device_kind";

    /// <summary>
    ///     What the token is for: always <see cref="AccessUse" />. A token of any other use, should the key ever
    ///     sign one, is refused as an access token.
    /// </summary>
    public const string TokenUse = "token_use";

    public const string AccessUse = "access";
}
