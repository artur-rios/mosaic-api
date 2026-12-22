using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Shared.Moving;

namespace ArturRios.Mosaic.Query.Output;

/// <summary>Where the vault was moved (UC-55 step 4); none while it was not.</summary>
public class VaultMoveQueryOutput : QueryOutput
{
    public VaultMoveOutput? Moved { get; init; }
}
