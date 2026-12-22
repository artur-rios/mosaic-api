using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Domain.Moving;

/// <summary>
///     Where a device moved the vault (UC-55 step 4): the kind of remote and its address, as the other devices are shown it
///     when they find the move (step 5), so they connect to it.
/// </summary>
/// <param name="Kind">The kind of remote, or a device that keeps the vault alone (AF-05).</param>
/// <param name="Address">
///     A server's address, an absolute <c>http</c> or <c>https</c> URL; none for a device; for a folder or a drive, what
///     the app shows of it, if anything.
/// </param>
public sealed record VaultMoveTarget(VaultMoveKind Kind, string? Address)
{
    /// <summary>The longest address kept.</summary>
    public const int MaximumAddressLength = 2048;

    /// <summary>
    ///     Whether the target is one the server records: a kind there is; for a server, an absolute <c>http</c> or
    ///     <c>https</c> URL; for a device, no address; for a folder or a drive, no address or a non-blank one; never longer
    ///     than <see cref="MaximumAddressLength" />.
    /// </summary>
    public bool IsValid => Enum.IsDefined(Kind) && Kind switch
    {
        VaultMoveKind.Server => IsServerAddress(Address),
        VaultMoveKind.Device => Address is null,
        _ => Address is null || (!string.IsNullOrWhiteSpace(Address) && Address.Length <= MaximumAddressLength)
    };

    /// <summary>Whether this is the same target as <paramref name="other" />: its kind and its address, exactly.</summary>
    public bool IsSameAs(VaultMoveTarget other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return Kind == other.Kind && string.Equals(Address, other.Address, StringComparison.Ordinal);
    }

    private static bool IsServerAddress(string? address) =>
        address is { Length: > 0 and <= MaximumAddressLength }
        && Uri.TryCreate(address, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
        && string.IsNullOrEmpty(uri.UserInfo);
}
