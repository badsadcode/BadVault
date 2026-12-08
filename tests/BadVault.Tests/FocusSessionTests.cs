using BadVault.Services;
using Xunit;

namespace BadVault.Tests;

public class FocusSessionTests
{
    private static readonly DateTime T0 = new(2026, 12, 8, 20, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Words_written_is_the_net_change_across_notes()
    {
        var s = new FocusSession(FocusGoalKind.Words, 500, T0);
        s.Observe("a.md", 100);
        s.Observe("a.md", 180);
        s.Observe("b.md", 40);
        s.Observe("b.md", 30);       // deleted 10 words in b
        Assert.Equal(70, s.WordsWritten);
    }

    [Fact]
    public void Never_negative()
    {
        var s = new FocusSession(FocusGoalKind.Words, 500, T0);
        s.Observe("a.md", 100);
        s.Observe("a.md", 20);
        Assert.Equal(0, s.WordsWritten);
        Assert.Equal(0, s.Progress(T0));
    }

    [Fact]
    public void Word_goal_progress_and_reached_once()
    {
        var s = new FocusSession(FocusGoalKind.Words, 200, T0);
        s.Observe("a.md", 0);
        s.Observe("a.md", 100);
        Assert.Equal(0.5, s.Progress(T0), 3);
        Assert.False(s.JustReached(T0));
        s.Observe("a.md", 250);
        Assert.Equal(1, s.Progress(T0));
        Assert.True(s.JustReached(T0));
        Assert.False(s.JustReached(T0));
        Assert.Equal("250 / 200 words  🎯", s.Describe(T0));
    }

    [Fact]
    public void Minute_goal_uses_the_clock()
    {
        var s = new FocusSession(FocusGoalKind.Minutes, 25, T0);
        Assert.Equal("10 / 25 min", s.Describe(T0.AddMinutes(10.5)));
        Assert.Equal(0.4, s.Progress(T0.AddMinutes(10)), 3);
        Assert.True(s.JustReached(T0.AddMinutes(25)));
    }

    [Fact]
    public void No_goal_just_counts()
    {
        var s = new FocusSession(FocusGoalKind.None, 0, T0);
        s.Observe("a.md", 10);
        s.Observe("a.md", 11);
        Assert.Equal("1 word · 3 min", s.Describe(T0.AddMinutes(3)));
        Assert.False(s.IsReached(T0.AddHours(5)));
    }

    [Fact]
    public void A_goal_without_a_target_is_no_goal()
    {
        var s = new FocusSession(FocusGoalKind.Words, 0, T0);
        Assert.Equal(FocusGoalKind.None, s.Goal);
    }
}

public class FocusParagraphTests
{
    private static (int, int) Find(string text, int caret)
    {
        var lines = text.Split('\n');
        return FocusParagraph.Find(i => lines[i - 1], lines.Length, caret);
    }

    private const string Doc = "# Title\nFirst line\nsecond line\n\nAnother para\n## Sub\nUnder sub\n";

    [Fact] public void Middle_of_a_paragraph() => Assert.Equal((2, 3), Find(Doc, 3));
    [Fact] public void A_heading_stands_alone() => Assert.Equal((1, 1), Find(Doc, 1));
    [Fact] public void Paragraph_stops_at_a_heading() => Assert.Equal((5, 5), Find(Doc, 5));
    [Fact] public void Text_after_a_heading() => Assert.Equal((7, 7), Find(Doc, 7));
    [Fact] public void A_blank_line_is_just_itself() => Assert.Equal((4, 4), Find(Doc, 4));
    [Fact] public void Caret_out_of_range_is_clamped() => Assert.Equal((8, 8), Find(Doc, 99));
    [Fact] public void Hashtag_is_not_a_heading() => Assert.Equal((1, 2), Find("#tag at start\nmore", 2));
}
