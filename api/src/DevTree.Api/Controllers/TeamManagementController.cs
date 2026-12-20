using System.ComponentModel.DataAnnotations;
using DevTree.Application;
using DevTree.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace DevTree.Api.Controllers;

public record SaveTeamRequest([Required, StringLength(40, MinimumLength = 3)] string Name, [StringLength(120)] string? Institution,
    Guid? CoachUserId = null, int? VirtualCoachId = null);
public record SetCoachRequest(Guid? CoachUserId, int? VirtualCoachId);
public record AddMemberRequest([Required] Guid UserId);
public record SaveVirtualCoachRequest([Required, StringLength(100, MinimumLength = 2)] string Name, [StringLength(256)] string? Email, [StringLength(120)] string? Institution);

// ICPC style registration: a coach registers teams (they are assigned to that coach automatically) and fills them with
// their own students. An admin sees and manages every team. The coach is always taken from the sign-in, never from the request.
[ApiController, Authorize(Policy = Policies.CoachOnly)]
[Route("api/manage/teams")]
public class TeamManagementController(TeamManagementService service, IConfiguration config) : ControllerBase
{
    private TeamManagementService.Actor Who => new(CurrentUser.Id(User), User.IsInRole(Role.Admin));

    [HttpGet]
    public Task<IActionResult> List(CancellationToken ct) => Run(async () => Ok(await service.ListAsync(Who, ct)));

    [HttpGet("{id:int}")]
    public Task<IActionResult> Get(int id, CancellationToken ct) => Run(async () => Ok(await service.GetAsync(Who, id, ct)));

    [HttpPost]
    public Task<IActionResult> Create(SaveTeamRequest r, CancellationToken ct) =>
        Run(async () => Ok(new { id = await service.CreateAsync(Who, r.Name, r.Institution, r.CoachUserId, r.VirtualCoachId, ct) }));

    [HttpPut("{id:int}")]
    public Task<IActionResult> Update(int id, SaveTeamRequest r, CancellationToken ct) =>
        Run(async () => { await service.UpdateAsync(Who, id, r.Name, r.Institution, ct); return NoContent(); });

    [HttpPut("{id:int}/coach")]
    public Task<IActionResult> SetCoach(int id, SetCoachRequest r, CancellationToken ct) =>
        Run(async () => { await service.SetCoachAsync(Who, id, r.CoachUserId, r.VirtualCoachId, ct); return NoContent(); });

    [HttpDelete("{id:int}")]
    public Task<IActionResult> Delete(int id, CancellationToken ct) =>
        Run(async () => { await service.DeleteAsync(Who, id, ct); return NoContent(); });

    [HttpPost("{id:int}/members")]
    public Task<IActionResult> AddMember(int id, AddMemberRequest r, CancellationToken ct) =>
        Run(async () => { await service.AddMemberAsync(Who, id, r.UserId, ct); return NoContent(); });

    [HttpDelete("{id:int}/members/{userId:guid}")]
    public Task<IActionResult> RemoveMember(int id, Guid userId, CancellationToken ct) =>
        Run(async () => { await service.RemoveMemberAsync(Who, id, userId, ct); return NoContent(); });

    [HttpPost("{id:int}/invite")]
    public Task<IActionResult> Invite(int id, CancellationToken ct) =>
        Run(async () =>
        {
            var token = await service.InviteAsync(Who, id, ct);
            return Ok(new { link = $"{config["App:PublicUrl"]!.TrimEnd('/')}/join?token={Uri.EscapeDataString(token)}" });
        });

    // Students who are not in a team yet. A coach sees only their own students; emails are for admins only.
    [HttpGet("free-students")]
    public Task<IActionResult> FreeStudents([FromQuery, StringLength(60)] string? q, CancellationToken ct) =>
        Run(async () => Ok(await service.FreeStudentsAsync(Who, q, ct)));

    private async Task<IActionResult> Run(Func<Task<IActionResult>> action)
    {
        try { return await action(); }
        catch (TeamException e)
        {
            var status = e.Code switch
            {
                "InvalidName" or "InvalidCoach" => 400,
                "NotFound" => 404,
                "Forbidden" => 403,
                _ => 409,
            };
            return Problem(statusCode: status, title: e.Message);
        }
    }
}

public record PromoteCoachRequest([Required, EmailAddress] string Email);
public record StudentCoachRequest(Guid? CoachUserId);
public record RenameCoachRequest([Required, StringLength(100, MinimumLength = 2)] string DisplayName);

// How coach accounts work: a person registers like anyone else, then an admin gives them the Coach role here.
// Coaches are never created by self-service. Virtual coaches are names on file with no account.
[ApiController, Authorize(Policy = Policies.AdminOnly)]
[Route("api/manage/coaches")]
public class CoachAdminController(TeamManagementService service, ITeamManagementStore store, UserManager<User> users) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) => Ok(await service.ListCoachesAsync(ct));

    // Students and the coach that follows each one (emails are visible to admins only, which this whole controller is).
    [HttpGet("students")]
    public async Task<IActionResult> Students([FromQuery, StringLength(60)] string? q, CancellationToken ct) => Ok(await service.ListStudentsAsync(q, ct));

    [HttpPut("students/{id:guid}/coach")]
    public Task<IActionResult> SetStudentCoach(Guid id, StudentCoachRequest r, CancellationToken ct) =>
        Run(async () => { await service.SetStudentCoachAsync(id, r.CoachUserId, ct); return NoContent(); });

    [HttpPost]
    public async Task<IActionResult> Promote(PromoteCoachRequest r)
    {
        var user = await users.FindByEmailAsync(r.Email.Trim());
        if (user is null) return Problem(statusCode: 404, title: "No account with that email. The person must register first.");
        if (!user.EmailConfirmed) return Problem(statusCode: 409, title: "That account has not confirmed its email yet. Wait until it has before making it a coach.");
        if (await users.IsInRoleAsync(user, Role.Admin)) return Problem(statusCode: 409, title: "That account is an admin already.");
        if (await users.IsInRoleAsync(user, Role.Coach)) return Problem(statusCode: 409, title: "That account is a coach already.");
        await users.RemoveFromRolesAsync(user, await users.GetRolesAsync(user));
        await users.AddToRoleAsync(user, Role.Coach);
        user.CoachId = null; // a coach is not a student of another coach
        await users.UpdateAsync(user);
        await users.UpdateSecurityStampAsync(user); // forces a fresh sign-in so the new role applies
        return NoContent();
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Rename(Guid id, RenameCoachRequest r)
    {
        var user = await users.FindByIdAsync(id.ToString());
        if (user is null || !await users.IsInRoleAsync(user, Role.Coach)) return NotFound();
        user.DisplayName = r.DisplayName.Trim();
        return (await users.UpdateAsync(user)).Succeeded ? NoContent() : Problem(statusCode: 409, title: "Could not save. Try again.");
    }

    // Takes the Coach role away. Their teams stay (without a coach) so an admin can reassign them.
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Demote(Guid id, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(id.ToString());
        if (user is null || !await users.IsInRoleAsync(user, Role.Coach)) return NotFound();
        await store.ReleaseCoachAsync(id, ct);
        await users.RemoveFromRoleAsync(user, Role.Coach);
        await users.AddToRoleAsync(user, Role.Student);
        await users.UpdateSecurityStampAsync(user);
        return NoContent();
    }

    [HttpPost("virtual")]
    public Task<IActionResult> CreateVirtual(SaveVirtualCoachRequest r, CancellationToken ct) =>
        Run(async () => Ok(new { id = await service.CreateVirtualCoachAsync(r.Name, r.Email, r.Institution, ct) }));

    [HttpPut("virtual/{id:int}")]
    public Task<IActionResult> UpdateVirtual(int id, SaveVirtualCoachRequest r, CancellationToken ct) =>
        Run(async () => { await service.UpdateVirtualCoachAsync(id, r.Name, r.Email, r.Institution, ct); return NoContent(); });

    [HttpDelete("virtual/{id:int}")]
    public Task<IActionResult> DeleteVirtual(int id, CancellationToken ct) =>
        Run(async () => { await service.DeleteVirtualCoachAsync(id, ct); return NoContent(); });

    private async Task<IActionResult> Run(Func<Task<IActionResult>> action)
    {
        try { return await action(); }
        catch (TeamException e) { return Problem(statusCode: e.Code == "NotFound" ? 404 : 400, title: e.Message); }
    }
}
