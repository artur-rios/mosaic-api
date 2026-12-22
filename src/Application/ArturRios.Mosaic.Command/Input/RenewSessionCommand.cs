using ArturRios.Mediator.Command;

namespace ArturRios.Mosaic.Command.Input;

/// <summary>
///     A device exchanging its renewal token for new tokens (UC-05 step 1): <c>POST /api/sessions/renew</c>. The token
///     is never logged (NFR-10).
/// </summary>
public class RenewSessionCommand : BaseCommand
{
    public string? RenewalToken { get; set; }
}
