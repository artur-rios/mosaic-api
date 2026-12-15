using ArturRios.Mediator.Command;
using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.WebApi.Filters;
using ArturRios.Mosaic.WebApi.Security;
using ArturRios.Output;
using ArturRios.Util.WebApi.AspNetCore;
using ArturRios.Util.WebApi.Security.Extensions;
using Microsoft.AspNetCore.Mvc;

namespace ArturRios.Mosaic.WebApi.Controllers;

/// <summary>
///     The content key endpoints (System Requirements Document §5.3): reading the calling device's vault content keys to
///     unlock it (UC-10), with the keys sealed to it when it was paired (UC-11), storing a new project's key (UC-28), and
///     replacing the keys a removed device held (UC-59): the replacement's claim, a key's successor, and retiring a key.
/// </summary>
/// <remarks>
///     The account is the one the device's access token names, so a device reads only its own account's keys. The
///     answers hold wrapped keys, which are never logged nor stored by a cache (NFR-10).
/// </remarks>
[Route("api/keys")]
public class KeysController(CommandMediator commands, QueryMediator queries) : Controller
{
    /// <summary>The largest body a key's creation takes: one wrapped key and its kind, with room to spare.</summary>
    public const int MaximumBodyBytes = 16 * 1024;

    /// <summary>
    ///     <c>GET /api/keys</c> (UC-10 step 3, FR-VK-15): <c>{ contentKeys }</c>, every current content key of the calling
    ///     device's account as <c>{ id, wrappedKey }</c>, wrapped by the vault key, in base64, sorted by identifier. Only a
    ///     full device receives them: an agent device gets none. With them, <c>sealedKeys</c>: the keys sealed to the
    ///     calling device when it was paired (UC-11, FR-VK-18), each <c>{ kind, contentKeyId, contentKeyKind, sealedKey }</c>,
    ///     the vault key for a full device or its projects' content keys for an agent device. 401 without a valid access
    ///     token; 410 with <c>vaultDeletedAt</c> when the server deleted the vault after its subscription ended (UC-76).
    /// </summary>
    [HttpGet]
    [Route("")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<ContentKeysQueryOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<ContentKeysQueryOutput>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<DataOutput<ContentKeysQueryOutput>>(StatusCodes.Status410Gone)]
    public async Task<IActionResult> List()
    {
        var device = HttpContext.GetUser<DeviceSessionUser>()!;

        var output = await queries.ExecuteQueryAsync<GetContentKeysQuery, ContentKeysQueryOutput>(
            new GetContentKeysQuery { AccountId = device.AccountId, DeviceId = device.DeviceId, DeviceKind = device.Kind }, HttpContext.RequestAborted);

        return output.ToActionResult(statusMap: VaultMessageMap.Statuses).Result!;
    }

    /// <summary>
    ///     <c>PUT /api/keys/{id}</c> (UC-28 step 3, FR-VK-15): stores a new project's content key under the identifier
    ///     <paramref name="id" />, a UUID made on the device, given in the body as <c>{ kind, wrappedKey }</c>, the kind
    ///     <c>Project</c> and the key wrapped by the vault key on the device, in base64. The account's full devices then
    ///     read it with <c>GET /api/keys</c>. 201 when it is stored; 200 when the same key was already stored, by an earlier
    ///     try whose answer was lost; 400 when the key is not one Mosaic makes, or not a project's; 401 without a valid
    ///     access token; 403 for an agent device, which cannot create projects; 404 when the account has no vault; 409 when
    ///     the account holds another key under the identifier, which stays. With <c>replaces</c>, the key is the successor of
    ///     a project key due that a removed agent device held (UC-59 step 3), stored by the device holding the replacement's
    ///     claim, and the key it replaces takes no upload from then on; with <c>vaultKeyVersion</c>, a key wrapped by a vault
    ///     key replaced since is refused. 409 too when another device holds the claim, when this device does not hold it for
    ///     a successor, when the key replaced is not due or the vault key version changed; 413 for a body over
    ///     <see cref="MaximumBodyBytes" />; 503 when it cannot be stored now.
    /// </summary>
    [RefusedOnceMoved]
    [HttpPut]
    [Route("{id}")]
    [RequestSizeLimit(MaximumBodyBytes)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<CreateContentKeyCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<CreateContentKeyCommandOutput>>(StatusCodes.Status201Created)]
    [ProducesResponseType<DataOutput<CreateContentKeyCommandOutput>>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<CreateContentKeyCommandOutput>>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<DataOutput<CreateContentKeyCommandOutput>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<DataOutput<CreateContentKeyCommandOutput>>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType<DataOutput<CreateContentKeyCommandOutput>>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Create([FromRoute] string id, [FromBody] CreateContentKeyCommand? command)
    {
        if (Request.ContentLength > MaximumBodyBytes)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge,
                DataOutput<object?>.New.WithError(AuthController.BodyTooLarge));
        }

        var device = HttpContext.GetUser<DeviceSessionUser>()!;
        command ??= new CreateContentKeyCommand();
        command.AccountId = device.AccountId;
        command.DeviceKind = device.Kind;
        command.DeviceId = device.DeviceId;
        command.Id = id;

        // Not with the request's token: a key that is being stored is stored, even if the device stops waiting.
        var output = await commands.ExecuteCommandAsync<CreateContentKeyCommand, CreateContentKeyCommandOutput>(command,
            CancellationToken.None);

        return output.ToActionResult(statusMap: VaultMessageMap.Statuses).Result!;
    }

    /// <summary>
    ///     <c>PUT /api/keys/replacement-claim</c> (UC-59, FR-VK-21): claims the vault's key replacement for the calling full
    ///     device, or renews its claim, for two minutes: one device replaces the keys at a time. 200 with
    ///     <c>{ deviceId, deviceName, expiresAt }</c>; 401 without a valid access token; 403 for an agent device; 409 with
    ///     the holder when another device holds it; 503 when it cannot be saved now.
    /// </summary>
    [RefusedOnceMoved]
    [HttpPut]
    [Route("replacement-claim")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<ClaimKeyReplacementCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<ClaimKeyReplacementCommandOutput>>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<DataOutput<ClaimKeyReplacementCommandOutput>>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<DataOutput<ClaimKeyReplacementCommandOutput>>(StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> Claim() => ClaimAsync(false);

    /// <summary>
    ///     <c>DELETE /api/keys/replacement-claim</c> (UC-59): lets the calling device's claim go, once its replacement is done
    ///     or given up. 200 whether it held one or not; 401 without a valid access token; 403 for an agent device.
    /// </summary>
    [HttpDelete]
    [Route("replacement-claim")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<ClaimKeyReplacementCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<ClaimKeyReplacementCommandOutput>>(StatusCodes.Status403Forbidden)]
    public Task<IActionResult> Release() => ClaimAsync(true);

    private async Task<IActionResult> ClaimAsync(bool release)
    {
        var device = HttpContext.GetUser<DeviceSessionUser>()!;

        var output = await commands.ExecuteCommandAsync<ClaimKeyReplacementCommand, ClaimKeyReplacementCommandOutput>(
            new ClaimKeyReplacementCommand
            {
                AccountId = device.AccountId,
                DeviceId = device.DeviceId,
                DeviceKind = device.Kind,
                Release = release
            }, CancellationToken.None);

        return output.ToActionResult(statusMap: VaultMessageMap.Statuses).Result!;
    }

    /// <summary>
    ///     <c>DELETE /api/keys/{id}</c> (UC-59 step 5, FR-VK-19): retires a replaced content key once no item the vault keeps
    ///     is encrypted with it, its history entries, comments and conflict copies included: its wrapped bytes are erased,
    ///     and the keys sealed of it to agent devices are deleted. The calling device must hold the replacement's claim.
    ///     200 with <c>{ id, retired }</c>, and again for a key retired already; 401 without a valid access token; 403 for
    ///     an agent device; 404 when the vault has no such key; 409 when the device does not hold the claim, the key has no
    ///     successor, or an item kept is still encrypted with it; 503 when it cannot be saved now.
    /// </summary>
    [RefusedOnceMoved]
    [HttpDelete]
    [Route("{id}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<RetireContentKeyCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<RetireContentKeyCommandOutput>>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<DataOutput<RetireContentKeyCommandOutput>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<DataOutput<RetireContentKeyCommandOutput>>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<DataOutput<RetireContentKeyCommandOutput>>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Retire([FromRoute] string id)
    {
        var device = HttpContext.GetUser<DeviceSessionUser>()!;

        // Not with the request's token: a retirement that has begun is saved or refused as one unit.
        var output = await commands.ExecuteCommandAsync<RetireContentKeyCommand, RetireContentKeyCommandOutput>(
            new RetireContentKeyCommand
            {
                AccountId = device.AccountId,
                DeviceId = device.DeviceId,
                DeviceKind = device.Kind,
                Id = id
            }, CancellationToken.None);

        return output.ToActionResult(statusMap: VaultMessageMap.Statuses).Result!;
    }
}
