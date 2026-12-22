using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Output;
using ArturRios.Util.WebApi.AspNetCore;
using ArturRios.Util.WebApi.Security.Attributes;
using Microsoft.AspNetCore.Mvc;

namespace ArturRios.Mosaic.WebApi.Controllers;

/// <summary>
///     <c>GET /api/server</c> (UC-71, FR-BL-01, FR-BL-14): whether this server takes payments and, when it does, the plans
///     with their storage, item size and prices, monthly and yearly, in USD (before tax) and BRL; when it does not, no
///     plans and the server's own limits.
/// </summary>
/// <remarks>
///     Anyone may read it (System Requirements Document §7). It is not rate limited, like <c>/api/about</c>: the answer is
///     the server's configuration and the payment provider's prices, the same for every caller, read without the database
///     and with the prices cached, and a limit would let opening the plans spend what sign-ins need. Caches may keep it for <see cref="CacheSeconds" />.
/// </remarks>
[Route("api/server")]
public class ServerController(QueryMediator queries) : Controller
{
    /// <summary>How long a cache may keep the answer: it changes only when the server's configuration does.</summary>
    public const int CacheSeconds = 300;

    [HttpGet]
    [Route("")]
    [AllowAnonymous]
    [ResponseCache(Duration = CacheSeconds, Location = ResponseCacheLocation.Any)]
    [ProducesResponseType<DataOutput<ServerQueryOutput>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get()
    {
        var output = await queries.ExecuteQueryAsync<GetServerQuery, ServerQueryOutput>(
            new GetServerQuery(), HttpContext.RequestAborted);

        return output.ToActionResult().Result!;
    }
}
