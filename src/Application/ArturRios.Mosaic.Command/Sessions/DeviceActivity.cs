using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mosaic.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Sessions;

/// <summary>
///     Records that a device is active (System Requirements Document §4.5, <c>Device.LastActiveAt</c>), for the device list
///     (UC-14, FR-DV-01): when it connects live to the sync hub. Renewing its session records it too (UC-05 step 3), and
///     so will syncing (UC-15).
/// </summary>
/// <remarks>
///     <para>
///         Last activity is coarse on purpose: a write per request would turn every read into a write. A device in use
///         renews its session once per access token (15 minutes by default) and connects live when it starts or comes back
///         online, so its last activity is right to within an access token's lifetime. A connection records it only when
///         the last one recorded is at least <see cref="Granularity" /> old, so a device reconnecting in a loop writes
///         once per <see cref="Granularity" />.
///     </para>
///     <para>
///         Only a device whose session has not ended is recorded, and a failure is logged and swallowed: the activity
///         never decides whether the device may connect.
///     </para>
/// </remarks>
public class DeviceActivity(IAsyncRepository<Device, long> devices, TimeProvider clock, ILogger<DeviceActivity> logger)
{
    /// <summary>The least time between two recordings of one device's activity.</summary>
    public static readonly TimeSpan Granularity = TimeSpan.FromMinutes(5);

    /// <summary>
    ///     Records the device <paramref name="deviceId" /> of the account <paramref name="accountId" /> as active now;
    ///     answers whether it wrote.
    /// </summary>
    public async Task<bool> RecordAsync(Guid accountId, Guid deviceId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var before = now - Granularity;

        var device = await devices.Query()
            .FirstOrDefaultAsync(x => x.PublicId == deviceId && x.Account.PublicId == accountId
                                                              && x.Session.EndedAt == null
                                                              && x.LastActiveAt <= before, cancellationToken);

        if (device is null)
        {
            return false;
        }

        device.LastActiveAt = now;

        var saved = await devices.UpdateAsync(device, CancellationToken.None);

        if (!saved.Success)
        {
            logger.LogWarning("Could not record a device's last activity: {Errors}", saved.Errors);

            return false;
        }

        return true;
    }
}
