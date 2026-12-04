using ArturRios.Mediator.Query;

namespace ArturRios.Mosaic.Query.Output;

/// <summary>Only whether the code is valid: never why not, nor anything else Heimdall knows of it (FR-AC-02).</summary>
public class CheckInvitationQueryOutput : QueryOutput
{
    public bool Valid { get; init; }
}
