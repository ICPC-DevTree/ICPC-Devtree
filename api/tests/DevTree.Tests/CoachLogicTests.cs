using DevTree.Application;
using static DevTree.Tests.TestData;

namespace DevTree.Tests;

public class CoachLogicTests
{
    private static StudentRow Student(string name, string? handle, int daysSinceLastSubmission = -1) =>
        new(Guid.NewGuid(), name, handle, 0, daysSinceLastSubmission < 0 ? null : Now.AddDays(-daysSinceLastSubmission));

    [Fact]
    public void A_student_with_a_handle_and_no_activity_for_a_week_is_stuck()
    {
        var roster = CoachLogic.Roster(
            [Student("Idle", "idle", 8), Student("Active", "active", 2), Student("Never", "never"), Student("NoHandle", null)], [], [], Now);

        Assert.True(roster.Single(r => r.Name == "Idle").Stuck);
        Assert.False(roster.Single(r => r.Name == "Active").Stuck);
        Assert.True(roster.Single(r => r.Name == "Never").Stuck);
        // Without a handle nothing can be tracked, so nobody is called stuck.
        Assert.False(roster.Single(r => r.Name == "NoHandle").Stuck);
    }

    [Fact]
    public void Exactly_seven_days_idle_counts_as_stuck()
    {
        var roster = CoachLogic.Roster([Student("Edge", "edge", CoachLogic.StuckDays)], [], [], Now);

        Assert.True(roster[0].Stuck);
    }

    [Fact]
    public void Stuck_students_are_listed_first()
    {
        var roster = CoachLogic.Roster([Student("Anna", "a", 1), Student("Zed", "z", 20)], [], [], Now);

        Assert.Equal(["Zed", "Anna"], roster.Select(r => r.Name).ToArray());
    }

    [Fact]
    public void Attendance_is_counted_per_student_for_the_listed_sessions_only()
    {
        var amr = Student("Amr", "amr", 1);
        var sessions = new[] { new SessionRecord(1, Now, "BFS"), new SessionRecord(2, Now, "DP") };
        var attendance = new[] { new AttendanceRow(1, amr.UserId), new AttendanceRow(2, amr.UserId), new AttendanceRow(99, amr.UserId) };

        var entry = CoachLogic.Roster([amr], sessions, attendance, Now).Single();

        Assert.Equal(2, entry.Attended);
        Assert.Equal(2, entry.SessionsTotal);
    }

    [Fact]
    public void Solved_problems_list_each_solver_once_and_the_most_solved_first()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var names = new Dictionary<Guid, string> { [a] = "Amr", [b] = "Salma" };
        var rows = new[]
        {
            new SolvedRow(a, 1, "Easy", 800, Now.AddDays(-2)), new SolvedRow(b, 1, "Easy", 800, Now.AddDays(-1)),
            new SolvedRow(a, 2, "Hard", 1900, Now.AddDays(-1)),
        };

        var solved = CoachLogic.SolvedByProblem(rows, names);

        Assert.Equal("Easy", solved[0].Title);
        Assert.Equal(["Amr", "Salma"], solved[0].Solvers.ToArray());
    }
}

public class CsvTests
{
    [Theory]
    [InlineData("=HYPERLINK(\"http://evil\")", "\"'=HYPERLINK(\"\"http://evil\"\")\"")]
    [InlineData("+1", "'+1")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    [InlineData("plain", "plain")]
    [InlineData("a,b", "\"a,b\"")]
    public void Cells_cannot_turn_into_spreadsheet_formulas_and_are_quoted_when_needed(string input, string expected) =>
        Assert.Equal(expected, Csv.Cell(input));

    [Fact]
    public void Build_writes_a_header_and_rows_with_CRLF()
    {
        var csv = Csv.Build(["Name", "Solved"], [["Amr", 3]]);

        Assert.Equal("Name,Solved\r\nAmr,3\r\n", csv);
    }

    [Fact]
    public void Null_cells_are_empty()
    {
        Assert.Equal("", Csv.Cell(null));
    }
}
