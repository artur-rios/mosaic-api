using ArturRios.Mediator.Command;
using ArturRios.Mosaic.Shared.Devices;

namespace ArturRios.Mosaic.Command.Output;

/// <summary>
///     A project taken from an agent device (UC-60 step 3): its key is due to be replaced, and the keys due now, which the
///     app hands to the key replacement (UC-59).
/// </summary>
public class TakeProjectCommandOutput : CommandOutput
{
    /// <summary>The agent device's public identifier.</summary>
    public Guid DeviceId { get; init; }

    /// <summary>The project's content key, taken from it.</summary>
    public Guid KeyId { get; init; }

    /// <summary>Whether it held the key until now: false when it was taken already, and nothing changed.</summary>
    public bool Removed { get; init; }

    /// <summary>The keys due to be replaced, this one's included.</summary>
    public KeyReplacementOutput KeyReplacement { get; init; } = new();
}
