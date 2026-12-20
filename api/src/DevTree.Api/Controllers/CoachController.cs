using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text;
using DevTree.Application;
using DevTree.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DevTree.Api.Controllers;

public record CreateSessionRequest([Required, StringLength(100, MinimumLength = 1)] string Title, [Required] string Date);
public record AttendanceRequest([Required, MaxLength(2000)] List<Guid> UserIds);

// Coaches see display names and Codeforces handles only; emails are never exposed here.
// A coach sees only their own students and sessions; an admin sees everyone (see Scope).
[ApiController, Authorize(Policy = Policies.CoachOnly)]
[Route("api/coach")]
public class CoachController(ICoachStore store, TimeProvider clock) : ControllerBase
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    // The signed-in coach, or null (everyone) for an admin. Never read from the request.
    private Guid? Scope => User.IsInRole(Role.Admin) ? null : CurrentUser.Id(User);

    [HttpGet("roster")]
    public async Task<object> Roster(CancellationToken ct)
    {
        var roster = CoachLogic.Roster(await store.GetStudentsAsync(Scope, ct), await store.GetSessionsAsync(Scope, ct), await store.GetAttendanceAsync(Scope, ct), Now);
        return new { stuckDays = CoachLogic.StuckDays, students = roster };
    }

    [HttpGet("solved")]
    public async Task<IActionResult> Solved([FromQuery] int days = 30, CancellationToken ct = default)
    {
        if (days is < 1 or > 365) return Problem(statusCode: 400, title: "days must be between 1 and 365.");
        return Ok(await SolvedAsync(days, ct));
    }

    [HttpGet("sessions")]
    public async Task<object> Sessions(CancellationToken ct)
    {
        var attendance = (await store.GetAttendanceAsync(Scope, ct)).ToLookup(a => a.SessionId, a => a.UserId);
        return (await store.GetSessionsAsync(Scope, ct)).Select(s => new { s.Id, date = s.Date.ToString("yyyy-MM-dd"), s.Title, attendeeIds = attendance[s.Id].ToList() });
    }

    [HttpPost("sessions")]
    public async Task<IActionResult> CreateSession(CreateSessionRequest r, CancellationToken ct)
    {
        if (!DateTime.TryParseExact(r.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date)
            || Math.Abs((date - Now.Date).TotalDays) > 730)
            return Problem(statusCode: 400, title: "Date must look like 2026-12-18 and be within two years of today.");
        var id = await store.CreateSessionAsync(date, r.Title.Trim(), CurrentUser.Id(User), ct);
        return Created($"/api/coach/sessions/{id}", new { id });
    }

    [HttpPut("sessions/{id:int}/attendance")]
    public async Task<IActionResult> SetAttendance(int id, AttendanceRequest r, CancellationToken ct)
    {
        // Only real students can be marked present; unknown ids are dropped.
        var students = (await store.GetStudentsAsync(Scope, ct)).Select(s => s.UserId).ToHashSet();
        var ok = await store.SetAttendanceAsync(Scope, id, r.UserIds.Where(students.Contains).ToList(), ct);
        return ok ? NoContent() : NotFound();
    }

    [HttpDelete("sessions/{id:int}")]
    public async Task<IActionResult> DeleteSession(int id, CancellationToken ct) =>
        await store.DeleteSessionAsync(Scope, id, ct) ? NoContent() : NotFound();

    [HttpGet("export/{kind}.csv")]
    public async Task<IActionResult> Export(string kind, CancellationToken ct)
    {
        var students = await store.GetStudentsAsync(Scope, ct);
        var sessions = await store.GetSessionsAsync(Scope, ct);
        var attendance = await store.GetAttendanceAsync(Scope, ct);
        string csv;
        switch (kind)
        {
            case "roster":
                csv = Csv.Build(["Name", "Codeforces handle", "Solved", "Last submission (UTC)", "Days idle", "Stuck", "Sessions attended", "Sessions total"],
                    CoachLogic.Roster(students, sessions, attendance, Now).Select(r => (IEnumerable<object?>)
                        [r.Name, r.Handle, r.Solved, r.LastActiveAt?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), r.DaysIdle, r.Stuck ? "yes" : "no", r.Attended, r.SessionsTotal]));
                break;
            case "attendance":
                var present = attendance.Select(a => (a.SessionId, a.UserId)).ToHashSet();
                var ordered = sessions.OrderBy(s => s.Date).ThenBy(s => s.Id).ToList();
                csv = Csv.Build(["Name", "Codeforces handle", .. ordered.Select(s => $"{s.Date:yyyy-MM-dd} {s.Title}")],
                    students.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).Select(st => (IEnumerable<object?>)
                        [st.Name, st.Handle, .. ordered.Select(s => present.Contains((s.Id, st.UserId)) ? "1" : "0")]));
                break;
            case "solved":
                csv = Csv.Build(["Problem", "Rating", "Solvers count", "Solvers"],
                    (await SolvedAsync(30, ct)).Select(p => (IEnumerable<object?>)[p.Title, p.Rating, p.Solvers.Count, string.Join("; ", p.Solvers)]));
                break;
            default: return NotFound();
        }
        // The BOM lets Excel read Arabic names correctly.
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray();
        return File(bytes, "text/csv; charset=utf-8", $"devtree-{kind}-{Now:yyyyMMdd}.csv");
    }

    private async Task<IReadOnlyList<SolvedProblem>> SolvedAsync(int days, CancellationToken ct)
    {
        var students = (await store.GetStudentsAsync(Scope, ct)).ToDictionary(s => s.UserId, s => s.Name);
        var rows = (await store.GetSolvedSinceAsync(students.Keys.ToList(), Now.AddDays(-days), ct)).Where(r => students.ContainsKey(r.UserId)).ToList();
        return CoachLogic.SolvedByProblem(rows, students);
    }
}
