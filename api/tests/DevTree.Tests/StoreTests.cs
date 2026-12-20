using DevTree.Domain;
using DevTree.Infrastructure;
using DevTree.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace DevTree.Tests;

// Runs the real EF stores on the in-memory provider. (ExecuteDelete is not supported there, so deletes are not covered here.)
public class StoreTests
{
    private static readonly Guid StudentRole = Guid.Parse("8f1c2a10-0000-4000-8000-000000000001");

    private static DevTreeDbContext NewDb()
    {
        var db = new DevTreeDbContext(new DbContextOptionsBuilder<DevTreeDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        // The seeded roles (HasData) only exist after EnsureCreated on the in-memory provider.
        db.Database.EnsureCreated();
        return db;
    }

    private static User AddStudent(DevTreeDbContext db, string name, Guid? coachId)
    {
        var user = new User { DisplayName = name, Email = $"{name}@x.test", UserName = $"{name}@x.test", CoachId = coachId };
        db.Users.Add(user);
        db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = user.Id, RoleId = StudentRole });
        return user;
    }

    private static Problem AddProblem(DevTreeDbContext db, string source = "Codeforces", string id = "1A")
    {
        var problem = new Problem { Source = source, ExternalId = id, Title = "T " + id };
        db.Problems.Add(problem);
        return problem;
    }

    [Fact]
    public async Task A_coach_sees_only_their_own_students()
    {
        await using var db = NewDb();
        var coachA = Guid.NewGuid();
        var coachB = Guid.NewGuid();
        AddStudent(db, "amr", coachA);
        AddStudent(db, "salma", coachB);
        AddStudent(db, "nobody", null);
        await db.SaveChangesAsync();
        var store = new EfCoachStore(db);

        var seenByA = await store.GetStudentsAsync(coachA, default);
        var seenByB = await store.GetStudentsAsync(coachB, default);
        var seenByStranger = await store.GetStudentsAsync(Guid.NewGuid(), default);
        var seenByAdmin = await store.GetStudentsAsync(null, default);

        Assert.Equal(["amr"], seenByA.Select(s => s.Name).ToArray());
        Assert.Equal(["salma"], seenByB.Select(s => s.Name).ToArray());
        Assert.Empty(seenByStranger);
        Assert.Equal(3, seenByAdmin.Count);
    }

    [Fact]
    public async Task Only_students_are_listed_not_coaches_or_admins()
    {
        await using var db = NewDb();
        var coach = Guid.NewGuid();
        AddStudent(db, "amr", coach);
        var teacher = new User { DisplayName = "teacher", CoachId = coach };
        db.Users.Add(teacher);
        db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = teacher.Id, RoleId = Guid.Parse("8f1c2a10-0000-4000-8000-000000000002") });
        await db.SaveChangesAsync();

        var students = await new EfCoachStore(db).GetStudentsAsync(coach, default);

        Assert.Equal(["amr"], students.Select(s => s.Name).ToArray());
    }

    [Fact]
    public async Task A_coach_sees_only_their_own_sessions_and_attendance()
    {
        await using var db = NewDb();
        var coachA = Guid.NewGuid();
        var coachB = Guid.NewGuid();
        var student = AddStudent(db, "amr", coachA);
        var sessionA = new TrainingSession { Title = "A's session", Date = DateTime.UtcNow.Date, CreatedById = coachA };
        var sessionB = new TrainingSession { Title = "B's session", Date = DateTime.UtcNow.Date, CreatedById = coachB };
        db.TrainingSessions.AddRange(sessionA, sessionB);
        await db.SaveChangesAsync();
        db.Attendances.AddRange(
            new Attendance { SessionId = sessionA.Id, UserId = student.Id },
            new Attendance { SessionId = sessionB.Id, UserId = student.Id });
        await db.SaveChangesAsync();
        var store = new EfCoachStore(db);

        var sessions = await store.GetSessionsAsync(coachA, default);
        var attendance = await store.GetAttendanceAsync(coachA, default);

        Assert.Equal(["A's session"], sessions.Select(s => s.Title).ToArray());
        Assert.Equal([sessionA.Id], attendance.Select(a => a.SessionId).ToArray());
        Assert.Equal(2, (await store.GetSessionsAsync(null, default)).Count);
    }

    [Fact]
    public async Task A_coach_cannot_set_attendance_on_another_coachs_session()
    {
        await using var db = NewDb();
        var coachA = Guid.NewGuid();
        var coachB = Guid.NewGuid();
        var session = new TrainingSession { Title = "B's", Date = DateTime.UtcNow.Date, CreatedById = coachB };
        db.TrainingSessions.Add(session);
        await db.SaveChangesAsync();

        // The answer is "not found", exactly as for a session that does not exist.
        Assert.False(await new EfCoachStore(db).SetAttendanceAsync(coachA, session.Id, [Guid.NewGuid()], default));
    }

    [Fact]
    public async Task Solved_problems_are_listed_for_the_given_students_only()
    {
        await using var db = NewDb();
        var mine = AddStudent(db, "mine", null);
        var other = AddStudent(db, "other", null);
        var problem = AddProblem(db);
        await db.SaveChangesAsync();
        db.Submissions.AddRange(
            new Submission { UserId = mine.Id, ProblemId = problem.Id, Verdict = Verdict.Accepted, Language = "C++17", CreatedAt = DateTime.UtcNow },
            new Submission { UserId = other.Id, ProblemId = problem.Id, Verdict = Verdict.Accepted, Language = "C++17", CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();

        var rows = await new EfCoachStore(db).GetSolvedSinceAsync([mine.Id], DateTime.UtcNow.AddDays(-1), default);

        Assert.Equal([mine.Id], rows.Select(r => r.UserId).ToArray());
    }

    [Fact]
    public async Task Marking_a_problem_solved_is_idempotent_and_counts_as_solved()
    {
        await using var db = NewDb();
        var user = AddStudent(db, "amr", null);
        var problem = AddProblem(db);
        await db.SaveChangesAsync();
        var store = new EfSubmissionStore(db, null!);

        Assert.True(await store.MarkSolvedAsync(user.Id, problem.Id, default));
        Assert.True(await store.MarkSolvedAsync(user.Id, problem.Id, default));

        Assert.Equal(1, await db.Submissions.CountAsync());
        Assert.Equal([problem.Id], (await store.GetSolvedProblemIdsAsync(user.Id, default)).ToArray());
    }

    [Fact]
    public async Task Unknown_and_contest_problems_cannot_be_marked()
    {
        await using var db = NewDb();
        var user = AddStudent(db, "amr", null);
        var secret = AddProblem(db, source: "Arena", id: "C1");
        await db.SaveChangesAsync();
        var store = new EfSubmissionStore(db, null!);

        Assert.False(await store.MarkSolvedAsync(user.Id, 9999, default));
        Assert.False(await store.MarkSolvedAsync(user.Id, secret.Id, default));
        Assert.Equal(0, await db.Submissions.CountAsync());
    }

    [Fact]
    public async Task Unmarking_removes_only_the_hand_made_solve_of_that_user()
    {
        await using var db = NewDb();
        var me = AddStudent(db, "me", null);
        var friend = AddStudent(db, "friend", null);
        var problem = AddProblem(db);
        await db.SaveChangesAsync();
        db.Submissions.Add(new Submission { UserId = me.Id, ProblemId = problem.Id, Verdict = Verdict.WrongAnswer, Language = "C++17", ExternalId = "cf-1" });
        await db.SaveChangesAsync();
        var store = new EfSubmissionStore(db, null!);
        await store.MarkSolvedAsync(me.Id, problem.Id, default);
        await store.MarkSolvedAsync(friend.Id, problem.Id, default);

        await store.UnmarkSolvedAsync(me.Id, problem.Id, default);

        Assert.Empty(await store.GetSolvedProblemIdsAsync(me.Id, default));
        Assert.Equal([problem.Id], (await store.GetSolvedProblemIdsAsync(friend.Id, default)).ToArray());
        Assert.Equal(1, await db.Submissions.CountAsync(s => s.UserId == me.Id && s.ExternalId == "cf-1"));
    }

    [Fact]
    public async Task An_imported_accepted_submission_also_shows_as_solved()
    {
        await using var db = NewDb();
        var user = AddStudent(db, "amr", null);
        var problem = AddProblem(db);
        await db.SaveChangesAsync();
        db.Submissions.Add(new Submission { UserId = user.Id, ProblemId = problem.Id, Verdict = Verdict.Accepted, Language = "C++17", ExternalId = "cf-9" });
        await db.SaveChangesAsync();

        var ids = await new EfSubmissionStore(db, null!).GetSolvedProblemIdsAsync(user.Id, default);

        Assert.Equal([problem.Id], ids.ToArray());
    }
}
