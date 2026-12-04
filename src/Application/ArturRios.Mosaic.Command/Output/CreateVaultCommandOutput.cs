using ArturRios.Mediator.Command;

namespace ArturRios.Mosaic.Command.Output;

/// <summary>The vault created (UC-09 step 4): the server holds its envelopes and its first content keys.</summary>
public class CreateVaultCommandOutput : CommandOutput
{
    /// <summary>Whether the vault's keys are stored.</summary>
    public bool Created { get; init; }

    /// <summary>How many content keys were stored with the envelopes.</summary>
    public int ContentKeys { get; init; }
}
