using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace ArturRios.Mosaic.Domain.Sessions;

/// <summary>
///     The renewal tokens of device sessions (FR-AC-09, NFR-09): 32 random bytes in base64url, handed to the device
///     once. The server keeps only their SHA-256, so its database holds nothing a device could sign in with.
/// </summary>
public static class RenewalTokens
{
    public const int ByteLength = 32;

    /// <summary>A new renewal token, from the system's cryptographically strong generator.</summary>
    public static string New() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(ByteLength));

    /// <summary>What the server stores of <paramref name="token" />: the SHA-256 of its text.</summary>
    public static byte[] HashOf(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}
