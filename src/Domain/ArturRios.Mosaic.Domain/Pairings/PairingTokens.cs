using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace ArturRios.Mosaic.Domain.Pairings;

/// <summary>
///     A pairing's two long secrets (UC-11): the one-time secret its QR code carries beside the pairing's identifier, and
///     the claim token the new device receives when it asks to pair and claims its keys and session with. Each is 32
///     random bytes in base64url, handed out once; the server keeps only their SHA-256.
/// </summary>
/// <remarks>
///     The claim token is what lets only the device that asked finish the pairing: the code stays on the other device's
///     screen, where someone else could read it after the new device has used it.
/// </remarks>
public static class PairingTokens
{
    public const int ByteLength = 32;

    /// <summary>The longest token looked up: the server's have 43 characters.</summary>
    public const int MaximumLength = 128;

    /// <summary>A new secret or claim token, from the system's cryptographically strong generator.</summary>
    public static string New() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(ByteLength));

    /// <summary>What the server stores of <paramref name="token" />: the SHA-256 of its text.</summary>
    public static byte[] HashOf(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}
