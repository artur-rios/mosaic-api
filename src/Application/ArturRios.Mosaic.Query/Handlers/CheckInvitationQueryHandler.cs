using ArturRios.Mediator.Query.Interfaces;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Output;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Query.Handlers;

/// <summary>
///     Relays an invitation code check to Heimdall (UC-01 step 2 and AF-01, FR-AC-02) and reports only whether the
///     code is valid. Heimdall unavailable or answering outside its contract makes the check unavailable (503,
///     FR-AC-17); Heimdall refusing for too many attempts is passed on as a 429 with its wait.
/// </summary>
/// <remarks>
///     A blank code, or one longer than any invitation, is answered as not valid without asking Heimdall. The code
///     is never logged (Operations &amp; Infrastructure Document §3).
/// </remarks>
public class CheckInvitationQueryHandler(IHeimdallClient heimdall, ILogger<CheckInvitationQueryHandler> logger)
    : IQueryHandlerAsync<CheckInvitationQuery, CheckInvitationQueryOutput>
{
    /// <summary>The longest code passed on: Heimdall's codes are much shorter.</summary>
    public const int MaximumCodeLength = 64;

    public async Task<DataOutput<CheckInvitationQueryOutput?>> HandleAsync(CheckInvitationQuery query,
        CancellationToken cancellationToken = default)
    {
        var code = query.Code?.Trim() ?? string.Empty;

        if (code.Length is 0 or > MaximumCodeLength)
        {
            return Checked(false);
        }

        var result = await heimdall.CheckInvitationAsync(code, cancellationToken);

        if (result is { Answered: true, StatusCode: 429 })
        {
            return RateLimitedOutput.Refuse<CheckInvitationQueryOutput?>(IdentityMessages.TooManyAttempts,
                result.RetryAfter);
        }

        if (result is { Answered: true, StatusCode: 200, Body.Data: { } check })
        {
            return Checked(check.Valid);
        }

        logger.LogWarning("An invitation check could not be relayed: Heimdall answered {Failure} {StatusCode}",
            result.Failure, result.StatusCode);

        return DataOutput<CheckInvitationQueryOutput?>.New.WithError(IdentityMessages.InvitationCheckUnavailable);
    }

    private static DataOutput<CheckInvitationQueryOutput?> Checked(bool valid) =>
        DataOutput<CheckInvitationQueryOutput?>.New
            .WithData(new CheckInvitationQueryOutput { Valid = valid })
            .WithMessage(IdentityMessages.InvitationChecked);
}
