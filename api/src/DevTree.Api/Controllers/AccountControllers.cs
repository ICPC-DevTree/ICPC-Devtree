using System.ComponentModel.DataAnnotations;
using DevTree.Application;
using DevTree.Infrastructure.Sync;
using Microsoft.EntityFrameworkCore;
using DevTree.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace DevTree.Api.Controllers;

public record ProfileDto(Guid Id, string Email, string DisplayName, string? CodeforcesHandle, IList<string> Roles, bool CodeforcesVerified = false);

public record HandleChallengeRequest(
    [Required, RegularExpression(@"^[A-Za-z0-9_.\-]{3,24}$", ErrorMessage = "Enter a valid Codeforces handle.")] string Handle);

public record UpdateProfileRequest(
    [Required, StringLength(100, MinimumLength = 2)] string DisplayName,
    [RegularExpression(@"^[A-Za-z0-9_.\-]{3,24}$", ErrorMessage = "Enter a valid Codeforces handle.")] string? CodeforcesHandle);

public record ChangePasswordRequest(
    [Required, StringLength(128)] string CurrentPassword,
    [Required, StringLength(128)] string NewPassword);

// Always acts on the signed-in user; no user id is accepted from the client.
[ApiController, Authorize]
[Route("api/profile")]
public class ProfileController(
    UserManager<User> users, SignInManager<User> signIn, ISubmissionStore submissions, SyncQueue sync,
    IEmailSender email, ILogger<ProfileController> logger, ICodeforcesClient codeforces, HandleChallenges challenges) : ControllerBase
{
    // Needs the current password. Every other session of this account ends (the security stamp changes);
    // this browser stays signed in.
    [HttpPost("change-password"), EnableRateLimiting(Policies.AuthRate)]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request, CancellationToken ct)
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Unauthorized();
        if (!await users.HasPasswordAsync(user))
            return Problem(statusCode: 400, title: "This account has no password yet. Use 'Forgot password' to set one.");

        // Wrong guesses count towards the lockout, like at sign-in.
        if (await users.IsLockedOutAsync(user) || !await users.CheckPasswordAsync(user, request.CurrentPassword))
        {
            if (!await users.IsLockedOutAsync(user)) await users.AccessFailedAsync(user);
            return Problem(statusCode: 400, title: "The current password is wrong, or the account is temporarily locked.");
        }
        await users.ResetAccessFailedCountAsync(user);

        if (request.NewPassword == request.CurrentPassword)
            return Problem(statusCode: 400, title: "Choose a password different from the current one.");

        var result = await users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
        if (!result.Succeeded)
        {
            foreach (var error in result.Errors) ModelState.AddModelError(error.Code, error.Description);
            return ValidationProblem(ModelState);
        }

        await signIn.RefreshSignInAsync(user);
        await NotifyAsync(user, "Your password was changed",
            "The password of your ICPC-DevTree account was just changed. If this was not you, reset it from the sign-in page and contact an administrator.", ct);
        return NoContent();
    }

    // Ends every other session (a lost phone, a shared computer) without changing the password.
    [HttpPost("sign-out-other-sessions")]
    public async Task<IActionResult> SignOutOtherSessions()
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Unauthorized();
        await users.UpdateSecurityStampAsync(user);
        await signIn.RefreshSignInAsync(user);
        return NoContent();
    }

    private async Task NotifyAsync(User user, string subject, string body, CancellationToken ct)
    {
        try { await email.SendAsync(user.Email!, subject, body, ct); }
        catch (Exception e) { logger.LogError("Could not send '{Subject}' ({Error})", subject, e.GetType().Name); }
    }

    [HttpGet]
    public async Task<ActionResult<ProfileDto>> Get()
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Unauthorized();
        return new ProfileDto(user.Id, user.Email!, user.DisplayName, user.CodeforcesHandle, await users.GetRolesAsync(user), user.CodeforcesVerified);
    }

    // Step 1 of proving ownership of a Codeforces handle: a one-time code to save in your own Codeforces profile.
    [HttpPost("codeforces/challenge"), EnableRateLimiting(Policies.AuthRate)]
    public async Task<IActionResult> HandleChallenge(HandleChallengeRequest request, CancellationToken ct)
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Unauthorized();
        if (await HandleTakenAsync(user.Id, request.Handle, ct))
            return Problem(statusCode: 409, title: "That handle is already verified by another account.");
        var c = challenges.Issue(user.Id, request.Handle);
        return Ok(new { handle = c.Handle, code = c.Code, expiresAt = c.ExpiresAt });
    }

    // Step 2: the server reads the public Codeforces profile and looks for the code. Only the owner can have put it there.
    [HttpPost("codeforces/verify"), EnableRateLimiting(Policies.AuthRate)]
    public async Task<IActionResult> VerifyHandle(CancellationToken ct)
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Unauthorized();
        if (challenges.BeginCheck(user.Id) is not { } c)
            return Problem(statusCode: 400, title: "There is no open verification, or it expired. Start again.");

        CodeforcesUser? cf;
        try { cf = await codeforces.GetUserAsync(c.Handle, ct); }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return Problem(statusCode: 502, title: "Codeforces is unavailable. Try again in a moment.");
        }
        if (cf is null) return Problem(statusCode: 400, title: "Codeforces does not know this handle.");

        string?[] fields = [cf.FirstName, cf.LastName, cf.Organization, cf.City];
        if (!fields.Any(f => f is not null && f.Contains(c.Code, StringComparison.OrdinalIgnoreCase)))
            return Problem(statusCode: 400, title: "The code was not found on that Codeforces profile. Save it in your first name, last name, organization or city, then check again.");

        if (await HandleTakenAsync(user.Id, cf.Handle, ct))
            return Problem(statusCode: 409, title: "That handle is already verified by another account.");

        var handleChanged = !string.Equals(user.CodeforcesHandle, cf.Handle, StringComparison.OrdinalIgnoreCase);
        user.CodeforcesHandle = cf.Handle;
        user.CodeforcesVerified = true;
        try
        {
            if (!(await users.UpdateAsync(user)).Succeeded) return Problem(statusCode: 409, title: "Could not save. Try again.");
        }
        catch (DbUpdateException) { return Problem(statusCode: 409, title: "That handle is already verified by another account."); }

        challenges.Clear(user.Id);
        if (handleChanged)
        {
            await submissions.ClearImportedAsync(user.Id, ct);
            sync.Reset(user.Id);
        }
        sync.Request(user.Id);
        return NoContent();
    }

    private Task<bool> HandleTakenAsync(Guid userId, string handle, CancellationToken ct) =>
        users.Users.AnyAsync(u => u.Id != userId && u.CodeforcesVerified && u.CodeforcesHandle == handle, ct);

    [HttpPut]
    public async Task<IActionResult> Update(UpdateProfileRequest request, CancellationToken ct)
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Unauthorized();

        user.DisplayName = request.DisplayName.Trim();
        var handle = string.IsNullOrWhiteSpace(request.CodeforcesHandle) ? null : request.CodeforcesHandle;
        var handleChanged = !string.Equals(user.CodeforcesHandle, handle, StringComparison.OrdinalIgnoreCase);
        user.CodeforcesHandle = handle;
        // A typed-in handle is only a claim. It becomes verified after the owner proves it (see codeforces/verify).
        if (handleChanged) { user.CodeforcesVerified = false; challenges.Clear(user.Id); }
        if (!(await users.UpdateAsync(user)).Succeeded) return Problem(statusCode: 409, title: "Could not save. Try again.");

        if (handleChanged)
        {
            // History from another handle must not be mixed in.
            await submissions.ClearImportedAsync(user.Id, ct);
            sync.Reset(user.Id);
            if (handle is not null) sync.Request(user.Id);
        }
        return NoContent();
    }
}

public record SetRoleRequest(
    [Required, EmailAddress] string Email,
    [Required, RegularExpression("^(Student|Coach|Admin)$")] string Role);

public record AssignCoachRequest([Required, EmailAddress] string StudentEmail, [EmailAddress] string? CoachEmail);

[ApiController, Authorize(Policy = Policies.AdminOnly)]
[Route("api/admin")]
public class AdminController(UserManager<User> users) : ControllerBase
{
    // Decides which coach follows which student. CoachEmail = null removes the assignment.
    [HttpPut("coach-assignment")]
    public async Task<IActionResult> AssignCoach(AssignCoachRequest request)
    {
        var student = await users.FindByEmailAsync(request.StudentEmail);
        if (student is null || !await users.IsInRoleAsync(student, Role.Student)) return NotFound();

        Guid? coachId = null;
        if (!string.IsNullOrWhiteSpace(request.CoachEmail))
        {
            var coach = await users.FindByEmailAsync(request.CoachEmail);
            if (coach is null || !await users.IsInRoleAsync(coach, Role.Coach)) return NotFound();
            coachId = coach.Id;
        }

        student.CoachId = coachId;
        return (await users.UpdateAsync(student)).Succeeded ? NoContent() : Problem(statusCode: 409, title: "Could not save. Try again.");
    }

    [HttpPut("role")]
    public async Task<IActionResult> SetRole(SetRoleRequest request)
    {
        var user = await users.FindByEmailAsync(request.Email);
        if (user is null) return NotFound();
        if (request.Role != Role.Student && !user.EmailConfirmed)
            return Problem(statusCode: 409, title: "That account has not confirmed its email yet. Wait until it has before giving it a staff role.");
        if (users.GetUserId(User) == user.Id.ToString())
            return Problem(statusCode: 400, title: "You cannot change your own role.");

        await users.RemoveFromRolesAsync(user, await users.GetRolesAsync(user));
        await users.AddToRoleAsync(user, request.Role);
        await users.UpdateSecurityStampAsync(user); // forces a fresh sign-in
        return NoContent();
    }
}
