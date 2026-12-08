namespace BadVault.Services;

public enum FocusGoalKind { None, Words, Minutes }

/// <summary>
/// One stint in Focus mode: when it started, how many words each note had when you first looked at it, and the goal.
/// "Words written" is the net change across every note touched (delete a paragraph and it goes down).
/// No WPF here, so it is unit-tested.
/// </summary>
public sealed class FocusSession
{
    private readonly Dictionary<string, int> _baseline = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _latest = new(StringComparer.OrdinalIgnoreCase);
    private bool _reached;

    public FocusGoalKind Goal { get; }
    public int Target { get; }
    public DateTime StartedUtc { get; }

    public FocusSession(FocusGoalKind goal, int target, DateTime startedUtc)
    {
        Goal = target > 0 ? goal : FocusGoalKind.None;
        Target = Math.Max(0, target);
        StartedUtc = startedUtc;
    }

    /// <summary>Report a note's current word count. The first report for a note is its starting point.</summary>
    public void Observe(string document, int words)
    {
        if (string.IsNullOrEmpty(document) || words < 0) return;
        _baseline.TryAdd(document, words);
        _latest[document] = words;
    }

    public int WordsWritten => Math.Max(0, _latest.Sum(kv => kv.Value - _baseline[kv.Key]));

    public TimeSpan Elapsed(DateTime nowUtc) => nowUtc > StartedUtc ? nowUtc - StartedUtc : TimeSpan.Zero;

    /// <summary>0..1 towards the goal (0 with no goal).</summary>
    public double Progress(DateTime nowUtc) => Goal switch
    {
        FocusGoalKind.Words => Math.Clamp(WordsWritten / (double)Target, 0, 1),
        FocusGoalKind.Minutes => Math.Clamp(Elapsed(nowUtc).TotalMinutes / Target, 0, 1),
        _ => 0,
    };

    public bool IsReached(DateTime nowUtc) => Goal != FocusGoalKind.None && Progress(nowUtc) >= 1;

    /// <summary>True exactly once: the first time the goal is met (for the little celebration).</summary>
    public bool JustReached(DateTime nowUtc)
    {
        if (_reached || !IsReached(nowUtc)) return false;
        _reached = true;
        return true;
    }

    /// <summary>"214 / 500 words", "12 / 25 min", or "214 words · 12 min" with no goal.</summary>
    public string Describe(DateTime nowUtc)
    {
        int minutes = (int)Elapsed(nowUtc).TotalMinutes;
        string words = WordsWritten == 1 ? "1 word" : $"{WordsWritten} words";
        string done = IsReached(nowUtc) ? "  🎯" : "";
        return Goal switch
        {
            FocusGoalKind.Words => $"{WordsWritten} / {Target} words{done}",
            FocusGoalKind.Minutes => $"{minutes} / {Target} min{done}",
            _ => $"{words} · {minutes} min",
        };
    }
}

/// <summary>Which lines count as "the paragraph you're in" for Focus mode's dimming.</summary>
public static class FocusParagraph
{
    /// <summary>
    /// The block of non-blank lines around <paramref name="caretLine"/> (1-based, like AvalonEdit). A heading is a
    /// paragraph of its own; on a blank line, it's just that line. <paramref name="lineText"/> gets 1-based numbers.
    /// </summary>
    public static (int First, int Last) Find(Func<int, string> lineText, int lineCount, int caretLine)
    {
        if (lineCount <= 0) return (1, 1);
        caretLine = Math.Clamp(caretLine, 1, lineCount);
        if (IsBlank(lineText(caretLine)) || IsHeading(lineText(caretLine))) return (caretLine, caretLine);

        int first = caretLine, last = caretLine;
        while (first > 1 && !IsBlank(lineText(first - 1)) && !IsHeading(lineText(first - 1))) first--;
        while (last < lineCount && !IsBlank(lineText(last + 1)) && !IsHeading(lineText(last + 1))) last++;
        return (first, last);
    }

    private static bool IsBlank(string s) => string.IsNullOrWhiteSpace(s);
    private static bool IsHeading(string s) => s.TrimStart().StartsWith('#') && s.TrimStart().TrimStart('#').StartsWith(' ');
}
