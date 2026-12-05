using ArturRios.Mediator.Command;
using ArturRios.Mosaic.Shared.Devices;

namespace ArturRios.Mosaic.Command.Output;

/// <summary>
///     The device removed (UC-14 step 3): its session has ended, and the keys due to be replaced now, which the app hands
///     to the key replacement (step 4).
/// </summary>
public class RemoveDeviceCommandOutput : CommandOutput
{
    /// <summary>The removed device's public identifier.</summary>
    public Guid DeviceId { get; init; }

    /// <summary>The keys removed devices held that are due to be replaced, this one's included.</summary>
    public KeyReplacementOutput KeyReplacement { get; init; } = new();
}
