using DevTree.Application;
using DevTree.Domain;
using static DevTree.Tests.TestData;

namespace DevTree.Tests;

public class ProgressCalculatorTests
{
    [Fact]
    public void A_problem_counts_as_solved_once_however_many_accepted_submissions_it_has()
    {
        var summary = ProgressCalculator.Summarize(
            [Row(1, Verdict.WrongAnswer, 3), Row(1, Verdict.Accepted, 2), Row(1, Verdict.Accepted, 1)], Now, 0);

        Assert.Equal(1, summary.Solved);
        Assert.Equal(1, summary.Attempted);
        Assert.Equal(3, summary.Submissions);
    }

    [Fact]
    public void A_problem_that_was_only_tried_is_attempted_but_not_solved()
    {
        var summary = ProgressCalculator.Summarize([Row(1, Verdict.WrongAnswer, 1), Row(1, Verdict.TimeLimit, 0)], Now, 0);

        Assert.Equal(0, summary.Solved);
        Assert.Equal(1, summary.Attempted);
    }

    [Fact]
    public void Streak_counts_consecutive_days_with_a_solve()
    {
        var summary = ProgressCalculator.Summarize(
            [Row(1, Verdict.Accepted, 0), Row(2, Verdict.Accepted, 1), Row(3, Verdict.Accepted, 2), Row(4, Verdict.Accepted, 5)], Now, 0);

        Assert.Equal(3, summary.CurrentStreak);
        Assert.Equal(3, summary.LongestStreak);
    }

    [Fact]
    public void Streak_stays_alive_until_a_whole_day_passes_without_a_solve()
    {
        var yesterdayOnly = ProgressCalculator.Summarize([Row(1, Verdict.Accepted, 1)], Now, 0);
        var threeDaysAgo = ProgressCalculator.Summarize([Row(1, Verdict.Accepted, 3)], Now, 0);

        Assert.Equal(1, yesterdayOnly.CurrentStreak);
        Assert.Equal(0, threeDaysAgo.CurrentStreak);
        Assert.Equal(1, threeDaysAgo.LongestStreak);
    }

    [Fact]
    public void The_last_30_days_follow_the_users_own_calendar()
    {
        var lateEvening = new DateTime(2026, 12, 18, 23, 0, 0, DateTimeKind.Utc);

        Assert.Equal(new DateOnly(2026, 12, 18), ProgressCalculator.Summarize([], lateEvening, 0).Last30Days[^1].Date);
        Assert.Equal(new DateOnly(2026, 12, 19), ProgressCalculator.Summarize([], lateEvening, 120).Last30Days[^1].Date);
        Assert.Equal(30, ProgressCalculator.Summarize([], lateEvening, 0).Last30Days.Count);
    }

    [Fact]
    public void A_topic_with_many_failures_is_reported_as_weak_first()
    {
        var rows = new List<SubmissionRow>
        {
            Row(1, Verdict.Accepted, 5, 1000, "dp"),
            Row(2, Verdict.WrongAnswer, 4, 1000, "dp"),
            Row(3, Verdict.WrongAnswer, 3, 1000, "dp"),
            Row(4, Verdict.TimeLimit, 2, 1000, "dp"),
        };

        var weak = ProgressCalculator.Summarize(rows, Now, 0).WeakTopics;

        Assert.Equal("dp", weak[0].Topic);
        Assert.Equal("solved 1 of 4 tried", weak[0].Reason);
    }

    [Fact]
    public void With_no_data_the_core_topics_are_suggested()
    {
        var weak = ProgressCalculator.Summarize([], Now, 0).WeakTopics;

        Assert.Equal(5, weak.Count);
        Assert.All(weak, w => Assert.Equal("none solved yet", w.Reason));
    }

    [Fact]
    public void Target_rating_starts_at_800_and_follows_the_median_of_recent_solves()
    {
        Assert.Equal(800, ProgressCalculator.Summarize([], Now, 0).TargetRating);

        var rows = new[] { Row(1, Verdict.Accepted, 3, 1000), Row(2, Verdict.Accepted, 2, 1000), Row(3, Verdict.Accepted, 1, 1000) };
        Assert.Equal(1100, ProgressCalculator.Summarize(rows, Now, 0).TargetRating);
    }

    [Fact]
    public void Recommendations_put_weak_topics_first_then_the_closest_rating()
    {
        var rows = new[]
        {
            Row(1, Verdict.Accepted, 4, 1000, "dp"), Row(2, Verdict.WrongAnswer, 3, 1000, "dp"),
            Row(3, Verdict.WrongAnswer, 2, 1000, "dp"), Row(4, Verdict.WrongAnswer, 1, 1000, "dp"),
        };
        var summary = ProgressCalculator.Summarize(rows, Now, 0);
        var unsolved = new[] { Item(10, 1100, "geometry"), Item(11, 1900, "dp"), Item(12, 1200, "dp") };

        var picked = ProgressCalculator.Recommend(unsolved, summary, 2);

        Assert.Equal([12, 11], picked.Select(p => p.Id).ToArray());
    }

    [Fact]
    public void Verdicts_are_counted_and_sorted_by_frequency()
    {
        var counts = ProgressCalculator.CountVerdicts(
            [Row(1, Verdict.WrongAnswer, 1), Row(2, Verdict.WrongAnswer, 1), Row(3, Verdict.Accepted, 1)]);

        Assert.Equal("WrongAnswer", counts[0].Verdict);
        Assert.Equal(2, counts[0].Count);
    }
}

public class LevelsTests
{
    [Theory]
    [InlineData(null, "unrated")]
    [InlineData(800, "beginner")]
    [InlineData(1199, "beginner")]
    [InlineData(1200, "intermediate")]
    [InlineData(1600, "advanced")]
    [InlineData(2100, "expert")]
    public void Rating_maps_to_a_level(int? rating, string level) => Assert.Equal(level, Levels.Of(rating));
}
