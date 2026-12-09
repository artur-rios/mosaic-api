using ArturRios.Mediator.Command;

namespace ArturRios.Mosaic.Command.Output;

/// <summary>A project's content key stored (UC-28 step 3): the account's full devices can fetch it.</summary>
public class CreateContentKeyCommandOutput : CommandOutput
{
    /// <summary>Whether this request stored it: false when it was already stored, by an earlier try of the same request.</summary>
    public bool Created { get; init; }
}
