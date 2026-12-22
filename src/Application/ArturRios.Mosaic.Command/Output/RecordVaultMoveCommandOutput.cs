using ArturRios.Mediator.Command;
using ArturRios.Mosaic.Shared.Moving;

namespace ArturRios.Mosaic.Command.Output;

/// <summary>The move recorded (UC-55 step 4), or, refused as another one stands, that one.</summary>
public class RecordVaultMoveCommandOutput : CommandOutput
{
    public VaultMoveOutput? Moved { get; init; }
}
