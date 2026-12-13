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
///     unlock it (UC-10), with the keys sealed to it when it was paired (UC-11), and storing a new project's key (UC-28).
///     Retiring keys (UC-59) joins it with its use case.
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
    ///     token.
    /// </summary>
    [HttpGet]
    [Route("")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<ContentKeysQueryOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<ContentKeysQueryOutput>>(StatusCodes.Status404NotFound)]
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
    ///     the account holds another key under the identifier, which stays; 413 for a body over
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
        command.Id = id;

        // Not with the request's token: a key that is being stored is stored, even if the device stops waiting.
        var output = await commands.ExecuteCommandAsync<CreateContentKeyCommand, CreateContentKeyCommandOutput>(command,
            CancellationToken.None);

        return output.ToActionResult(statusMap: VaultMessageMap.Statuses).Result!;
    }
}
