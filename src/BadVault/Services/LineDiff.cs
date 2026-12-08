namespace BadVault.Services;

public enum DiffKind { Same, Added, Removed }

/// <summary>One line of a diff. Line numbers are 1-based; 0 means "not in that version".</summary>
public readonly record struct DiffLine(DiffKind Kind, string Text, int OldLine, int NewLine);

/// <summary>
/// Line-based diff (Myers' O(ND) algorithm, as used by git). Used by the History window to show what
/// changed between a saved version and the current text.
/// </summary>
public static class LineDiff
{
    /// <summary>Beyond this many edits we stop looking for the minimal diff and report a coarse one.</summary>
    public const int MaxEdits = 4000;

    public static string[] SplitLines(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

    public static IReadOnlyList<DiffLine> Compute(string oldText, string newText) =>
        Compute(SplitLines(oldText), SplitLines(newText));

    public static IReadOnlyList<DiffLine> Compute(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        // Common prefix and suffix are cheap to peel off and make the real work much smaller.
        int pre = 0;
        while (pre < a.Count && pre < b.Count && a[pre] == b[pre]) pre++;
        int suf = 0;
        while (suf < a.Count - pre && suf < b.Count - pre && a[a.Count - 1 - suf] == b[b.Count - 1 - suf]) suf++;

        var result = new List<DiffLine>(Math.Max(a.Count, b.Count) + 8);
        for (int i = 0; i < pre; i++) result.Add(new DiffLine(DiffKind.Same, a[i], i + 1, i + 1));

        Middle(a, pre, a.Count - suf, b, pre, b.Count - suf, result);

        for (int i = suf; i > 0; i--)
        {
            int ai = a.Count - i, bi = b.Count - i;
            result.Add(new DiffLine(DiffKind.Same, a[ai], ai + 1, bi + 1));
        }
        return result;
    }

    /// <summary>Counts of added and removed lines, for summaries like "+12 −3".</summary>
    public static (int Added, int Removed) Stats(IReadOnlyList<DiffLine> diff) =>
        (diff.Count(d => d.Kind == DiffKind.Added), diff.Count(d => d.Kind == DiffKind.Removed));

    private static void Middle(IReadOnlyList<string> a, int a0, int a1, IReadOnlyList<string> b, int b0, int b1, List<DiffLine> output)
    {
        int n = a1 - a0, m = b1 - b0;
        if (n == 0 && m == 0) return;
        if (n == 0 || m == 0) { Coarse(a, a0, a1, b, b0, b1, output); return; }

        int max = Math.Min(n + m, MaxEdits);
        int off = max + 1;
        var v = new int[2 * max + 3];
        // trace[d] holds v[-(d+1) .. d+1] as it was before step d: all that backtracking needs, O(D²) memory.
        var trace = new List<int[]>();

        int found = -1;
        for (int d = 0; d <= max && found < 0; d++)
        {
            var slice = new int[2 * d + 3];
            Array.Copy(v, off - d - 1, slice, 0, slice.Length);
            trace.Add(slice);

            for (int k = -d; k <= d; k += 2)
            {
                int x = k == -d || (k != d && v[off + k - 1] < v[off + k + 1]) ? v[off + k + 1] : v[off + k - 1] + 1;
                int y = x - k;
                while (x < n && y < m && a[a0 + x] == b[b0 + y]) { x++; y++; }
                v[off + k] = x;
                if (x >= n && y >= m) { found = d; break; }
            }
        }

        if (found < 0) { Coarse(a, a0, a1, b, b0, b1, output); return; }

        // Walk back from (n, m) to (0, 0), collecting edits in reverse.
        var rev = new List<DiffLine>();
        int cx = n, cy = m;
        for (int d = found; d >= 0; d--)
        {
            var vv = trace[d];
            int Get(int k) => vv[k + d + 1];
            int k = cx - cy;
            int prevK = k == -d || (k != d && Get(k - 1) < Get(k + 1)) ? k + 1 : k - 1;
            int prevX = Get(prevK), prevY = prevX - prevK;
            while (cx > prevX && cy > prevY)
            {
                rev.Add(new DiffLine(DiffKind.Same, a[a0 + cx - 1], a0 + cx, b0 + cy));
                cx--; cy--;
            }
            if (d > 0)
            {
                if (cx == prevX) rev.Add(new DiffLine(DiffKind.Added, b[b0 + cy - 1], 0, b0 + cy));
                else rev.Add(new DiffLine(DiffKind.Removed, a[a0 + cx - 1], a0 + cx, 0));
            }
            cx = prevX; cy = prevY;
        }
        rev.Reverse();
        output.AddRange(rev);
    }

    private static void Coarse(IReadOnlyList<string> a, int a0, int a1, IReadOnlyList<string> b, int b0, int b1, List<DiffLine> output)
    {
        for (int i = a0; i < a1; i++) output.Add(new DiffLine(DiffKind.Removed, a[i], i + 1, 0));
        for (int i = b0; i < b1; i++) output.Add(new DiffLine(DiffKind.Added, b[i], 0, i + 1));
    }
}
