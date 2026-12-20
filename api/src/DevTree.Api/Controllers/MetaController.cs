using DevTree.Application;
using Microsoft.AspNetCore.Mvc;

namespace DevTree.Api.Controllers;

[ApiController]
[Route("api/meta")]
public class MetaController(IStatsService stats) : ControllerBase
{
    [HttpGet("stats")]
    [ProducesResponseType<PlatformStats>(StatusCodes.Status200OK)]
    public async Task<PlatformStats> Stats(CancellationToken ct) => await stats.GetAsync(ct);
}
