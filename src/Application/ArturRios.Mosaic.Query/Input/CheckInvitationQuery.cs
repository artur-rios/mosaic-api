using ArturRios.Mediator.Query;

namespace ArturRios.Mosaic.Query.Input;

/// <summary>
///     Whether an invitation code can be used in Mosaic's scope now (UC-01 step 2, FR-AC-02):
///     <c>POST /api/auth/invitations/check</c>. The code is never logged.
/// </summary>
public class CheckInvitationQuery : BaseQuery
{
    public string? Code { get; init; }
}
