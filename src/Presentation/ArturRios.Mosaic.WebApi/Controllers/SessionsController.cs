using System.Globalization;
using ArturRios.Mediator.Command;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Mosaic.WebApi.RateLimiting;
using ArturRios.Mosaic.WebApi.Security;
using ArturRios.Output;
using ArturRios.Util.WebApi.AspNetCore;
using ArturRios.Util.WebApi.Security.Attributes;
using ArturRios.Util.WebApi.Security.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ArturRios.Mosaic.WebApi.Controllers;

/// <summary>
///     The device session endpoints (System Requirements Document §5.1): renewing a session with its renewal token
///     (UC-05), and signing the calling device out (UC-06).
/// </summary>
/// <remarks>
///     <para>
///         A renewal carries no access token: the device's has usually expired, which is why it renews. The renewal
///         token in the body is the credential, so the endpoint is anonymous to the authentication middleware, and
///         rate-limited as the anonymous endpoints are (NFR-08), with budgets of its own: every device behind one
///         address renews every few minutes, which must not spend the budget their sign-ins share. Per address, the
///         <see cref="RateLimitingConfiguration.SessionRenewalAddressPolicy" /> policy
///         (<c>MOSAIC_RATE_LIMIT_RENEWAL_*</c>, 120 a minute); per session, once the token has named one,
///         <see cref="RateLimitScopes.SessionRenewal" /> (<c>MOSAIC_RATE_LIMIT_SESSION_*</c>, 10 a minute), so a stolen
///         or looping token cannot hammer it. Both answer 429 with <c>Retry-After</c>, and the session is kept: the
///         device retries once the wait is over.
///     </para>
///     <para>
///         No body is logged (NFR-10). A body declared over <see cref="AuthController.MaximumBodyBytes" /> is refused
///         with 413 before it is read.
///     </para>
/// </remarks>
[Route("api/sessions")]
public class SessionsController(CommandMediator commands) : Controller
{
    /// <summary>
    ///     <c>POST /api/sessions/renew</c> (UC-05, FR-AC-10, FR-AC-11): exchanges a renewal token for a new access token
    ///     and a new renewal token; 401 when the session has ended (AF-01, AF-02), 503 when Heimdall cannot say whether
    ///     the identity is still active (AF-03), 429 when the address or the session spent its renewal budget.
    /// </summary>
    [HttpPost]
    [Route("renew")]
    [AllowAnonymous]
    [RequestSizeLimit(AuthController.MaximumBodyBytes)]
    [EnableRateLimiting(RateLimitingConfiguration.SessionRenewalAddressPolicy)]
    [ProducesResponseType<DataOutput<RenewSessionCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<RenewSessionCommandOutput>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<RenewSessionCommandOutput>>(StatusCodes.Status503ServiceUnavailable)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Renew([FromBody] RenewSessionCommand? command)
    {
        if (Request.ContentLength > AuthController.MaximumBodyBytes)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge,
                DataOutput<object?>.New.WithError(AuthController.BodyTooLarge));
        }

        // Not with the request's token: once the renewal is decided, the session is renewed or ended as one unit.
        var output = await commands.ExecuteCommandAsync<RenewSessionCommand, RenewSessionCommandOutput>(
            command ?? new RenewSessionCommand(), CancellationToken.None);

        if (output is IRateLimitedOutput limited)
        {
            Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(limited.RetryAfter.TotalSeconds))
                .ToString(CultureInfo.InvariantCulture);
        }

        return output.ToActionResult(statusMap: IdentityMessageMap.Statuses).Result!;
    }

    /// <summary>
    ///     <c>DELETE /api/sessions/current</c> (UC-06, FR-AC-13): ends the calling device's session, whichever kind of
    ///     device it is, so its access token and renewal token stop working at once; 401 without a valid access token,
    ///     which is also what a device that has already signed out gets, and 503 when the session cannot be ended now.
    ///     The device is the one its access token names: the request carries nothing else.
    /// </summary>
    [HttpDelete]
    [Route("current")]
    [ProducesResponseType<DataOutput<SignOutCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<SignOutCommandOutput>>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> SignOutDevice()
    {
        var device = HttpContext.GetUser<DeviceSessionUser>()!;

        // Not with the request's token: a sign-out that has begun ends the session even if the device stops waiting.
        var output = await commands.ExecuteCommandAsync<SignOutCommand, SignOutCommandOutput>(
            new SignOutCommand { AccountId = device.AccountId, DeviceId = device.DeviceId }, CancellationToken.None);

        return output.ToActionResult(statusMap: IdentityMessageMap.Statuses).Result!;
    }
}
