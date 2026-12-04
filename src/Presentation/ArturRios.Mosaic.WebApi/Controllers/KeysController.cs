using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.WebApi.Security;
using ArturRios.Output;
using ArturRios.Util.WebApi.AspNetCore;
using ArturRios.Util.WebApi.Security.Extensions;
using Microsoft.AspNetCore.Mvc;

namespace ArturRios.Mosaic.WebApi.Controllers;

/// <summary>
///     The content key endpoints (System Requirements Document §5.3): reading the calling device's vault content keys to
///     unlock it (UC-10), with the keys sealed to it when it was paired (UC-11). Creating and retiring keys (UC-28, UC-59)
///     join it with their use cases.
/// </summary>
/// <remarks>
///     The account is the one the device's access token names, so a device reads only its own account's keys. The
///     answers hold wrapped keys, which are never logged nor stored by a cache (NFR-10).
/// </remarks>
[Route("api/keys")]
public class KeysController(QueryMediator queries) : Controller
{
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
}
