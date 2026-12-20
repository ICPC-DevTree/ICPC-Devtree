using System.ComponentModel.DataAnnotations;
using DevTree.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace DevTree.Api.Controllers;

public record CreateTeamRequest([Required, StringLength(40, MinimumLength = 3)] string Name);
public record TokenRequest([Required, StringLength(43, MinimumLength = 43)] string Token);

// Every action works on the signed-in user's own team; no team id is accepted from the client.
[ApiController, Authorize]
[Route("api/teams")]
public class TeamsController(TeamService teams, ITeamManagementStore management, IConfiguration config) : ControllerBase
{
    private Guid Me => CurrentUser.Id(User);

    [HttpGet("mine")]
    public async Task<IActionResult> Mine(CancellationToken ct) =>
        await Run(async () =>
        {
            var page = await teams.GetPageAsync(Me, ct);
            return Ok(new { team = page, coachName = page is null ? null : await management.GetTeamCoachNameAsync(page.Id, ct) });
        });

    [HttpPost]
    public Task<IActionResult> Create(CreateTeamRequest r, CancellationToken ct) =>
        Run(async () => { await teams.CreateAsync(Me, r.Name, ct); return NoContent(); });

    [HttpGet("suggestions")]
    public Task<IActionResult> Suggestions(CancellationToken ct) =>
        Run(async () => Ok(await teams.SuggestAsync(Me, ct)));

    [HttpPost("invite")]
    public Task<IActionResult> Invite(CancellationToken ct) =>
        Run(async () =>
        {
            var token = await teams.InviteAsync(Me, ct);
            return Ok(new { link = $"{config["App:PublicUrl"]!.TrimEnd('/')}/join?token={Uri.EscapeDataString(token)}" });
        });

    [HttpPost("preview"), EnableRateLimiting(Policies.AuthRate)]
    public Task<IActionResult> Preview(TokenRequest r, CancellationToken ct) =>
        Run(async () => Ok(await teams.PreviewAsync(r.Token, ct)));

    [HttpPost("join"), EnableRateLimiting(Policies.AuthRate)]
    public Task<IActionResult> Join(TokenRequest r, CancellationToken ct) =>
        Run(async () => { await teams.JoinAsync(Me, r.Token, ct); return NoContent(); });

    [HttpPost("leave")]
    public Task<IActionResult> Leave(CancellationToken ct) =>
        Run(async () => { await teams.LeaveAsync(Me, ct); return NoContent(); });

    [HttpDelete("members/{userId:guid}")]
    public Task<IActionResult> Remove(Guid userId, CancellationToken ct) =>
        Run(async () => { await teams.RemoveAsync(Me, userId, ct); return NoContent(); });

    private async Task<IActionResult> Run(Func<Task<IActionResult>> action)
    {
        try { return await action(); }
        catch (TeamException e)
        {
            var status = e.Code switch
            {
                "InvalidName" or "InvalidInvite" => 400,
                "NotInTeam" or "NotFound" => 404,
                "NotCaptain" or "NotAllowed" => 403,
                _ => 409,
            };
            return Problem(statusCode: status, title: e.Message);
        }
    }
}
