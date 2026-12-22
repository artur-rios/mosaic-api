using System.Reflection;
using ArturRios.Util.WebApi.Security.Attributes;
using Microsoft.AspNetCore.Mvc;

namespace ArturRios.Mosaic.WebApi.Controllers;

/// <summary>The running server's version.</summary>
/// <param name="Version">The release number, such as <c>0.1.0</c>.</param>
public sealed record AboutResponse(string Version);

/// <summary><c>GET /api/about</c>: the running version (Operations &amp; Infrastructure Document §5.1).</summary>
[Route("api/about")]
public class AboutController : Controller
{
    private static readonly string s_version = ReadVersion();

    [HttpGet]
    [Route("")]
    [AllowAnonymous]
    [ProducesResponseType<AboutResponse>(StatusCodes.Status200OK)]
    public ActionResult<AboutResponse> Get() => Ok(new AboutResponse(s_version));

    // The informational version carries "+<commit sha>" after the release number; only the number is shown.
    private static string ReadVersion()
    {
        var informational = typeof(Program).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";

        var plus = informational.IndexOf('+');

        return plus < 0 ? informational : informational[..plus];
    }
}
