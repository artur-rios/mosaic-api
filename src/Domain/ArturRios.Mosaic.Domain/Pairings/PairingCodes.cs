using System.Security.Cryptography;
using System.Text;

namespace ArturRios.Mosaic.Domain.Pairings;

/// <summary>
///     The 8-character code a pairing is typed with (UC-11 step 2, FR-VK-09, Business Rules BR-50): drawn uniformly from
///     31 characters that have no look-alike among them (no <c>0</c>/<c>O</c>, <c>1</c>/<c>I</c>/<c>L</c>), so a person
///     reading it from one screen types it on another without guessing. The server keeps only its SHA-256.
/// </summary>
/// <remarks>
///     31⁸ ≈ 8.5 × 10¹¹ codes (39.6 bits). A pairing lives a few minutes (<c>MOSAIC_PAIRING_LIFETIME_SECONDS</c>, 600 by
///     default) and its request endpoint answers one address 20 times a minute, so one address that guesses for a whole
///     lifetime hits a given open pairing with a chance of about 2 × 10⁻¹⁰; and a code guessed right only asks to pair,
///     which the User still has to approve on their own device, seeing the requester's name.
/// </remarks>
public static class PairingCodes
{
    /// <summary>Digits 2–9 and the capital letters but I, L and O.</summary>
    public const string Alphabet = "23456789ABCDEFGHJKMNPQRSTUVWXYZ";

    public const int Length = 8;

    /// <summary>The longest text read as a code before it is refused: a code with its separators and some spaces.</summary>
    public const int MaximumTypedLength = 32;

    /// <summary>A new code, from the system's cryptographically strong generator.</summary>
    public static string New() => new(RandomNumberGenerator.GetItems<char>(Alphabet, Length));

    /// <summary>
    ///     The code <paramref name="typed" /> holds, as the server stores it: capitals, without the spaces and hyphens a
    ///     person types it with; <see langword="null" /> when it is not 8 characters of the alphabet.
    /// </summary>
    public static string? Normalize(string? typed)
    {
        if (typed is null || typed.Length > MaximumTypedLength)
        {
            return null;
        }

        var code = new string([.. typed.Where(c => c is not (' ' or '-' or '\t')).Select(char.ToUpperInvariant)]);

        return code.Length == Length && code.All(c => Alphabet.Contains(c, StringComparison.Ordinal)) ? code : null;
    }

    /// <summary>What the server stores of a normalized <paramref name="code" />: the SHA-256 of its text.</summary>
    public static byte[] HashOf(string code) => SHA256.HashData(Encoding.UTF8.GetBytes(code));
}
