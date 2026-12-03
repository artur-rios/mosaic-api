using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ArturRios.Mosaic.Shared.Payments;

namespace ArturRios.Mosaic.Infrastructure.Paddle;

/// <summary>
///     Checks a notification's <c>Paddle-Signature</c> as Paddle documents it: the header is
///     <c>ts=&lt;unix seconds&gt;;h1=&lt;hex HMAC-SHA256&gt;</c>, and <c>h1</c> is the HMAC-SHA256, keyed with the
///     notification secret, of <c>&lt;ts&gt;:&lt;raw body&gt;</c>. More than one <c>h1</c> may be present while
///     Paddle rotates the secret; any of them matching is enough.
/// </summary>
/// <remarks>
///     <para>
///         The comparison is in constant time, so the time an answer takes says nothing about how close a forged
///         signature came. The timestamp must be within <see cref="PaddleOptions.SignatureTolerance" /> of the
///         server's clock, either way, so a captured notification cannot be replayed later (NFR-23).
///     </para>
///     <para>
///         With payments off there is no secret, and nothing verifies: every signature is a
///         <see cref="PaddleSignatureCheck.Mismatch" />.
///     </para>
/// </remarks>
public sealed class PaddleSignatureVerifier(PaymentsOptions payments, TimeProvider clock) : IPaddleSignatureVerifier
{
    private const int SignatureBytes = 32;

    public PaddleSignatureCheck Verify(string? signatureHeader, ReadOnlySpan<byte> rawBody)
    {
        if (string.IsNullOrWhiteSpace(signatureHeader))
        {
            return PaddleSignatureCheck.Missing;
        }

        if (!TryParse(signatureHeader, out var timestamp, out var signatures))
        {
            return PaddleSignatureCheck.Malformed;
        }

        if (payments.Paddle is not { } paddle)
        {
            return PaddleSignatureCheck.Mismatch;
        }

        var expected = Sign(paddle.NotificationSecret, timestamp, rawBody);

        if (!signatures.Any(signature => CryptographicOperations.FixedTimeEquals(signature, expected)))
        {
            return PaddleSignatureCheck.Mismatch;
        }

        var age = clock.GetUtcNow().ToUnixTimeSeconds() - long.Parse(timestamp, CultureInfo.InvariantCulture);

        return Math.Abs(age) > paddle.SignatureTolerance.TotalSeconds
            ? PaddleSignatureCheck.Stale
            : PaddleSignatureCheck.Valid;
    }

    /// <summary>The signature Paddle would send for <paramref name="rawBody" /> at <paramref name="timestamp" />.</summary>
    public static byte[] Sign(string secret, string timestamp, ReadOnlySpan<byte> rawBody)
    {
        var prefix = Encoding.UTF8.GetBytes(timestamp + ":");
        var payload = ArrayPool<byte>.Shared.Rent(prefix.Length + rawBody.Length);

        try
        {
            prefix.CopyTo(payload, 0);
            rawBody.CopyTo(payload.AsSpan(prefix.Length));

            return HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), payload.AsSpan(0, prefix.Length + rawBody.Length));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(payload, clearArray: true);
        }
    }

    private static bool TryParse(string header, out string timestamp, out List<byte[]> signatures)
    {
        timestamp = string.Empty;
        signatures = [];

        foreach (var part in header.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = part.IndexOf('=');

            if (separator <= 0)
            {
                return false;
            }

            var name = part[..separator];
            var value = part[(separator + 1)..];

            switch (name)
            {
                case "ts" when timestamp.Length == 0 && value.Length is > 0 and <= 12 && value.All(char.IsAsciiDigit):
                    timestamp = value;
                    break;
                case "ts":
                    return false;
                case "h1":
                    if (value.Length != SignatureBytes * 2 || !value.All(char.IsAsciiHexDigit))
                    {
                        return false;
                    }

                    signatures.Add(Convert.FromHexString(value));
                    break;
            }
        }

        return timestamp.Length > 0 && signatures.Count > 0;
    }
}
