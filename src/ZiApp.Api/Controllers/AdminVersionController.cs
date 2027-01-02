using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using ZiApp.Application.Security;

namespace ZiApp.Api.Controllers;

public sealed record ApiVersion(string Version);

[ApiController]
[Authorize(Policy = AuthorizationPolicies.SuperAdmin)]
[Route("api/admin/version")]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
public sealed class AdminVersionController : ControllerBase
{
    // The version is set in ZiApp.Api.csproj.
    private static readonly ApiVersion Current =
        new(typeof(AdminVersionController).Assembly.GetName().Version!.ToString(3));

    [HttpGet]
    public ActionResult<ApiVersion> Get() => Current;
}
