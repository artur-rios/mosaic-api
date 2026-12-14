using System.Globalization;
using ArturRios.Mediator.Command;
using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Mosaic.WebApi.Filters;
using ArturRios.Mosaic.WebApi.Security;
using ArturRios.Output;
using ArturRios.Util.WebApi.AspNetCore;
using ArturRios.Util.WebApi.Security.Extensions;
using Microsoft.AspNetCore.Mvc;

namespace ArturRios.Mosaic.WebApi.Controllers;

/// <summary>
///     The device endpoints (System Requirements Document §5.4): listing the account's devices and removing one (UC-14),
///     and sealing keys to one during a key replacement (UC-59).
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
    ///     <c>{ vaultKey, contentKeyIds, retiringKeyIds, claim, due }</c>: whether the vault key is due, the content keys due
    ///     without a successor, those with one that are not retired yet, and the device replacing them now,
    ///     <c>{ deviceId, deviceName, expiresAt }</c>, if any (UC-59). An agent device sees its own projects only, and no key replacement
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

    /// <summary>The largest body keys sealed to one device take: a sealed key per project, with room to spare.</summary>
    public const int MaximumSealBodyBytes = 512 * 1024;

    /// <summary>
    ///     <c>PUT /api/devices/{id}/keys</c> (UC-59 step 3, FR-VK-18, FR-VK-19): seals keys to a remaining device of the
    ///     account during a key replacement, <c>{ keys }</c>, each <c>{ contentKeyId, sealedKey }</c>: the vault key
    ///     (no <c>contentKeyId</c>) to a full device, or to an agent device the successor of a project key it held. A key
    ///     sealed to it already is sealed again. The calling device must hold the replacement's claim. 200 with
    ///     <c>{ deviceId, sealed }</c>, and the account's devices are told <c>KeysChanged</c>; 400 when a key is not one
    ///     Mosaic makes or not one the device may hold; 401 without a valid access token; 403 for an agent device; 404 when
    ///     the account has no such device signed in, a removed or former one included; 409 when the device does not hold
    ///     the claim; 413 for a body over <see cref="MaximumSealBodyBytes" />; 503 when it cannot be saved now.
    /// </summary>
    [RefusedOnceMoved]
    [HttpPut]
    [Route("{id:guid}/keys")]
    [RequestSizeLimit(MaximumSealBodyBytes)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<SealKeysCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<SealKeysCommandOutput>>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<SealKeysCommandOutput>>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<DataOutput<SealKeysCommandOutput>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<DataOutput<SealKeysCommandOutput>>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType<DataOutput<SealKeysCommandOutput>>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> SealKeys([FromRoute] Guid id, [FromBody] SealKeysCommand? command)
    {
        if (Request.ContentLength > MaximumSealBodyBytes)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge,
                DataOutput<object?>.New.WithError(AuthController.BodyTooLarge));
        }

        var device = HttpContext.GetUser<DeviceSessionUser>()!;
        command ??= new SealKeysCommand();
        command.AccountId = device.AccountId;
        command.DeviceId = device.DeviceId;
        command.DeviceKind = device.Kind;
        command.TargetDeviceId = id;

        // Not with the request's token: keys that are being sealed are sealed, even if the device stops waiting.
        var output = await commands.ExecuteCommandAsync<SealKeysCommand, SealKeysCommandOutput>(command,
            CancellationToken.None);

        return output.ToActionResult(statusMap: VaultMessageMap.Statuses).Result!;
    }
}
