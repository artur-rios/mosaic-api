using ArturRios.Data.Relational.Core.Entities;

namespace ArturRios.Mosaic.Domain.Entities;

/// <summary>
///     The one key replacement of an account's vault under way (UC-59): the full device that claimed it, until when
///     (FR-VK-21). Only that device stores new keys, seals them or retires old ones, so two full devices online never
///     replace the vault's keys at once. The device renews it while it works; a device that disappears lets it expire,
///     and another full device may then claim it and finish what the remote records.
/// </summary>
public class KeyReplacementClaim : Entity<long>
{
    /// <summary>How long a claim holds without being renewed: the device renews it every 30 seconds while it works.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);

    /// <summary>The account whose vault it is; one claim per account.</summary>
    public long AccountId { get; set; }

    public Account Account { get; set; } = null!;

    /// <summary>The device that holds it.</summary>
    public long DeviceId { get; set; }

    public Device Device { get; set; } = null!;

    /// <summary>When it stops holding unless renewed.</summary>
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>Whether it still holds at <paramref name="now" />.</summary>
    public bool IsLive(DateTimeOffset now) => ExpiresAt > now;

    /// <summary>Whether the device <paramref name="deviceId" /> holds it at <paramref name="now" />.</summary>
    public bool IsHeldBy(long deviceId, DateTimeOffset now) => DeviceId == deviceId && IsLive(now);

    /// <summary>
    ///     Gives the claim to the device <paramref name="device" /> until <see cref="Lifetime" /> after
    ///     <paramref name="now" />: a renewal by the device holding it, or the claim of an expired one.
    /// </summary>
    /// <returns>Whether it was given: <see langword="false" /> while another device holds it, which nothing changes.</returns>
    public bool GiveTo(Device device, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(device);

        if (IsLive(now) && DeviceId != device.Id)
        {
            return false;
        }

        Device = device;
        DeviceId = device.Id;
        ExpiresAt = now + Lifetime;

        return true;
    }
}
