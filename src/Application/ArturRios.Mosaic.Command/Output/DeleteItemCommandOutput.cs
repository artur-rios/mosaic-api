using ArturRios.Mediator.Command;

namespace ArturRios.Mosaic.Command.Output;

/// <summary>
///     A permanent deletion's answer (UC-52 step 2): the revision number the deletion took, which the change feed lists
///     the item at from now on, or, when the item is not in the Trash, its current revision.
/// </summary>
public class DeleteItemCommandOutput : CommandOutput
{
    /// <summary>The item.</summary>
    public Guid Id { get; init; }

    /// <summary>The number of its deletion, in the account's sequence.</summary>
    public long? Revision { get; init; }

    /// <summary>When it is not in the Trash: its current revision, which the device fetches to see why.</summary>
    public long? CurrentRevision { get; init; }
}
