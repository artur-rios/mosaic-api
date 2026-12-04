namespace ArturRios.Mosaic.Shared.Pairings;

/// <summary>
///     How pairings behave on this server (Operations &amp; Infrastructure Document §3): how long a pairing's QR code and
///     code work, from <c>MOSAIC_PAIRING_LIFETIME_SECONDS</c>.
/// </summary>
/// <param name="Lifetime">How long a pairing can be requested, approved and claimed after it opens.</param>
public sealed record PairingSettings(TimeSpan Lifetime)
{
    public const string LifetimeVariable = "MOSAIC_PAIRING_LIFETIME_SECONDS";

    /// <summary>Ten minutes: long enough to fetch the other device and type the code, short enough to guess nothing.</summary>
    public const int DefaultLifetimeSeconds = 600;

    public const int MinimumLifetimeSeconds = 60;

    public const int MaximumLifetimeSeconds = 3600;

    public static PairingSettings Default { get; } = new(TimeSpan.FromSeconds(DefaultLifetimeSeconds));
}
