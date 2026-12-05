using System.Globalization;
using ArturRios.Mediator.Command;
using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Mosaic.WebApi.Security;
using ArturRios.Output;
using ArturRios.Util.WebApi.AspNetCore;
using ArturRios.Util.WebApi.Security.Extensions;
using Microsoft.AspNetCore.Mvc;

namespace ArturRios.Mosaic.WebApi.Controllers;

/// <summary>
///     The device endpoints (System Requirements Document §5.4): listing the account's devices and removing one (UC-14).
///     Changing an agent device's projects (UC-60) joins them with its use case.
/// </summary>
/// <remarks>
///     The account and the calling device are the ones the device's access token names: the request carries nothing else
///     that names one, so a device only ever lists and removes its own account's devices. The answers are never stored by
///     a cache: they name the account's devices.
/// </remarks>
[Route("api/devices")]
public class DevicesController(CommandMediator commands, QueryMediator queries) : Controller
{
    /// <summary>
    ///     <c>GET /api/devices</c> (UC-14 step 1, FR-DV-01, FR-DV-05): <c>{ devices, keyReplacement }</c>, the account's
    ///     devices whose session has not ended, the earliest signed in first, each
    ///     <c>{ id, name, platform, client, kind, projects, signedInAt, lastActiveAt, current, encryptionPublicKey,
    ///     signingPublicKey }</c>, and the keys removed devices held that are due to be replaced,
    ///     <c>{ vaultKey, contentKeyIds, due }</c>. An agent device sees its own projects only, and no key replacement
    ///     (<see langword="null" />). 401 without a valid access token.
    /// </summary>
    [HttpGet]
    [Route("")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<DevicesQueryOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> List()
    {
        var device = HttpContext.GetUser<DeviceSessionUser>()!;

        var output = await queries.ExecuteQueryAsync<GetDevicesQuery, DevicesQueryOutput>(
            new GetDevicesQuery { AccountId = device.AccountId, DeviceId = device.DeviceId, DeviceKind = device.Kind },
            HttpContext.RequestAborted);

        return output.ToActionResult(statusMap: DeviceMessageMap.Statuses).Result!;
    }

    /// <summary>
    ///     <c>DELETE /api/devices/{id}</c> (UC-14 steps 2–3, FR-DV-02, FR-DV-03): removes another device of the account. Its
    ///     session ends, the keys sealed to it are revoked, it is told <c>DeviceSignedOut</c> on its live connections, which
    ///     are closed, and the keys it held are recorded as due to be replaced. 200 with
    ///     <c>{ deviceId, keyReplacement }</c> when it is removed, or was already; 401 without a valid access token; 403 for
    ///     an agent device (AF-04); 404 when the account has no such device, another account's included (AF-02); 409 for
    ///     the calling device itself, which signs out instead (AF-01); 429 with <c>Retry-After</c> for too many removals by
    ///     the account; 503 when it cannot be saved now.
    /// </summary>
    [HttpDelete]
    [Route("{id:guid}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<RemoveDeviceCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<RemoveDeviceCommandOutput>>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<DataOutput<RemoveDeviceCommandOutput>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<DataOutput<RemoveDeviceCommandOutput>>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<DataOutput<RemoveDeviceCommandOutput>>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<DataOutput<RemoveDeviceCommandOutput>>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Remove([FromRoute] Guid id)
    {
        var device = HttpContext.GetUser<DeviceSessionUser>()!;

        // Not with the request's token: a removal that has begun is saved or refused, even if the device stops waiting.
        var output = await commands.ExecuteCommandAsync<RemoveDeviceCommand, RemoveDeviceCommandOutput>(
            new RemoveDeviceCommand
            {
                AccountId = device.AccountId,
                DeviceId = device.DeviceId,
                DeviceKind = device.Kind,
                RemovedDeviceId = id
            }, CancellationToken.None);

        if (output is IRateLimitedOutput limited)
        {
            Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(limited.RetryAfter.TotalSeconds))
                .ToString(CultureInfo.InvariantCulture);
        }

        return output.ToActionResult(statusMap: DeviceMessageMap.Statuses).Result!;
    }
}
