using System.Security.Cryptography;
using DevTree.Domain;
using DevTree.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace DevTree.Infrastructure.Seed;

/// <summary>
/// Demo data for the judges: one coach, four students (one of them "stuck"), a team, solving history and
/// two training sessions. Passwords are random and returned ONCE to the caller (never stored in code or git).
/// Needs the problem library to be imported first (curated import).
/// </summary>
public static class DemoSeeder
{
    public const string Domain = "demo.devtree.local";
    private static readonly Guid CoachRole = Guid.Parse("8f1c2a10-0000-4000-8000-000000000002");
    private static readonly Guid StudentRole = Guid.Parse("8f1c2a10-0000-4000-8000-000000000001");

    public sealed record Account(string Email, string Password, string Role);

    /// <returns>The created accounts, or an empty list when the demo data already exists.</returns>
    public static async Task<IReadOnlyList<Account>> SeedAsync(DevTreeDbContext db, DateTime now, CancellationToken ct = default)
    {
        if (await db.Users.AnyAsync(u => u.Email == $"coach@{Domain}", ct)) return [];
        var problems = await db.Problems.Where(p => p.Source != "Arena").OrderBy(p => p.Id).Take(12).ToListAsync(ct);
        if (problems.Count < 6) throw new InvalidOperationException("Import the problem library first (POST /api/admin/import/curated).");

        var hasher = new PasswordHasher<User>();
        var accounts = new List<Account>();
        User Make(string name, string local, Guid roleId, string role, string? handle, Guid? coachId = null)
        {
            var password = NewPassword();
            var email = $"{local}@{Domain}";
            var u = new User
            {
                UserName = email, NormalizedUserName = email.ToUpperInvariant(),
                Email = email, NormalizedEmail = email.ToUpperInvariant(), EmailConfirmed = true,
                DisplayName = name, CodeforcesHandle = handle, CodeforcesVerified = handle is not null, CoachId = coachId, CreatedAt = now.AddDays(-60),
                SecurityStamp = Guid.NewGuid().ToString("N"), ConcurrencyStamp = Guid.NewGuid().ToString("N"),
            };
            u.PasswordHash = hasher.HashPassword(u, password);
            db.Users.Add(u);
            db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = u.Id, RoleId = roleId });
            accounts.Add(new Account(email, password, role));
            return u;
        }

        var coach = Make("Coach Demo", "coach", CoachRole, Role.Coach, null);
        var students = new[]
        {
            Make("Amr (active)", "amr", StudentRole, Role.Student, "demo_amr", coach.Id),
            Make("Salma (active)", "salma", StudentRole, Role.Student, "demo_salma", coach.Id),
            Make("Omar (rising)", "omar", StudentRole, Role.Student, "demo_omar", coach.Id),
            Make("Nour (stuck)", "nour", StudentRole, Role.Student, "demo_nour", coach.Id),
        };

        // How many of the first N problems each student solved, and how recently they last submitted.
        var plan = new[] { (Solved: 9, LastDaysAgo: 1), (Solved: 7, LastDaysAgo: 2), (Solved: 4, LastDaysAgo: 3), (Solved: 3, LastDaysAgo: 21) };
        var rng = new Random(2026); // fixed seed: the same demo every time
        for (var s = 0; s < students.Length; s++)
        {
            var (solved, lastDaysAgo) = plan[s];
            for (var i = 0; i < Math.Min(solved, problems.Count); i++)
            {
                var when = now.AddDays(-lastDaysAgo - (solved - 1 - i) * 2).AddMinutes(rng.Next(0, 600));
                if (rng.Next(3) == 0) // a failed attempt first, so the verdict chart has variety
                    db.Submissions.Add(Sub(students[s], problems[i], rng.Next(2) == 0 ? Verdict.WrongAnswer : Verdict.TimeLimit, when.AddMinutes(-20)));
                db.Submissions.Add(Sub(students[s], problems[i], Verdict.Accepted, when));
            }
        }

        var team = new Team { Name = "Demo Squad", CreatedBy = students[0], CreatedAt = now.AddDays(-30) };
        team.Members.Add(new TeamMember { User = students[0], JoinedAt = now.AddDays(-30) });
        team.Members.Add(new TeamMember { User = students[1], JoinedAt = now.AddDays(-29) });
        team.Members.Add(new TeamMember { User = students[2], JoinedAt = now.AddDays(-28) });
        db.Teams.Add(team);

        var day = now.Date;
        db.TrainingSessions.Add(new TrainingSession
        {
            Date = day.AddDays(-7), Title = "Graphs: BFS and DFS", CreatedById = coach.Id,
            Attendees = { new Attendance { User = students[0] }, new Attendance { User = students[1] }, new Attendance { User = students[3] } },
        });
        db.TrainingSessions.Add(new TrainingSession
        {
            Date = day.AddDays(-2), Title = "Dynamic programming basics", CreatedById = coach.Id,
            Attendees = { new Attendance { User = students[0] }, new Attendance { User = students[2] } },
        });

        await db.SaveChangesAsync(ct);
        return accounts;
    }

    private static Submission Sub(User u, Problem p, Verdict v, DateTime at) => new()
    {
        User = u, Problem = p, Verdict = v, Language = "C++17", CreatedAt = at,
        ExternalId = $"demo-{u.Email![..u.Email!.IndexOf('@')]}-{p.Id}-{(int)v}",
    };

    private static string NewPassword()
    {
        const string chars = "abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        Span<char> c = stackalloc char[16];
        for (var i = 0; i < c.Length; i++) c[i] = chars[RandomNumberGenerator.GetInt32(chars.Length)];
        return new string(c) + "!7"; // satisfies the policy: upper, lower, digit, symbol, 10+ chars
    }
}
