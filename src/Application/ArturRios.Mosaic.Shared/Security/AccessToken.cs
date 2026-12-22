namespace ArturRios.Mosaic.Shared.Security;

/// <summary>A device session's access token and when it stops working.</summary>
/// <param name="Token">The signed token, sent as <c>Authorization: Bearer …</c>. Never logged.</param>
/// <param name="ExpiresAt">When the token expires.</param>
public sealed record AccessToken(string Token, DateTimeOffset ExpiresAt);
