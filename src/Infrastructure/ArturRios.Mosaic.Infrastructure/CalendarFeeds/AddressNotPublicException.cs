namespace ArturRios.Mosaic.Infrastructure.CalendarFeeds;

/// <summary>
///     The pass-through refused to connect: the host resolves to an address that is not on the public internet
///     (<see cref="PublicAddresses" />, UC-43 AF-02). It never says which host or address (NFR-10).
/// </summary>
public sealed class AddressNotPublicException()
    : Exception("The calendar's address resolves to a private or local network.");
