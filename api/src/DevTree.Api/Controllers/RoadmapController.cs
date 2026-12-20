using System.ComponentModel.DataAnnotations;
using DevTree.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace DevTree.Api.Controllers;

// The next-topic roadmap of the signed-in student. The user id always comes from the session, never from the request.
[ApiController, Authorize]
[Route("api/roadmap")]
public class RoadmapController(RoadmapService roadmap) : ControllerBase
{
    [HttpGet]
    public Task<Roadmap> Get(CancellationToken ct) => roadmap.BuildAsync(CurrentUser.Id(User), ct);
}

// "Learn this topic" links (SerpApi). Optional: without a key the endpoint answers 503 and the app keeps working.
[ApiController, Authorize]
[Route("api/resources")]
public class ResourcesController(ILearningResources? resources = null) : ControllerBase
{
    [HttpGet, EnableRateLimiting(Policies.SearchRate)]
    public async Task<IActionResult> Get([FromQuery, Required, StringLength(40)] string topic, CancellationToken ct)
    {
        if (resources is null) return Problem(statusCode: 503, title: "Learning resources are not set up on this server.");
        // Only the known topics are searched, so nobody can spend the search quota on arbitrary text.
        if (!TopicCatalog.Topics.Contains(topic)) return Problem(statusCode: 400, title: "Unknown topic.");
        try
        {
            return Ok(await resources.FindAsync(topic, ct));
        }
        catch (ResourcesUnavailableException)
        {
            return Problem(statusCode: 502, title: "Could not load resources. Try again later.");
        }
    }
}
