using System.Text.RegularExpressions;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Folding;

namespace Grimoire.Editor;

/// <summary>
/// Code folding for each language. Each strategy is a function: text in, fold regions out.
/// They're deliberately simple scanners, not real parsers. Good enough for folding, cheap enough to run every second.
/// </summary>
public static partial class FoldingStrategies
{
    public static Func<ITextSource, IEnumerable<NewFolding>>? For(string languageId) => languageId switch
    {
        "csharp" => text => Braces(text, csharpRegions: true),
        "javascript" or "css" or "json" => text => Braces(text, csharpRegions: false),
        "lua" or "luau" => Lua,
        "html" or "xml" => Markup,
        "markdown" => Markdown,
        _ => null,
    };

    private static IEnumerable<NewFolding> Sorted(List<NewFolding> list)
    {
        list.Sort((a, b) => a.StartOffset.CompareTo(b.StartOffset));
        return list;
    }

    // ------------------------------------------------------------------ { } languages

    public static IEnumerable<NewFolding> Braces(ITextSource source, bool csharpRegions)
    {
        string text = source.Text;
        var result = new List<NewFolding>();
        var stack = new Stack<int>();
        var regions = new Stack<(int offset, string name)>();
        int i = 0, n = text.Length;
        while (i < n)
        {
            char c = text[i];
            // comments
            if (c == '/' && i + 1 < n && text[i + 1] == '/')
            {
                int eol = text.IndexOf('\n', i);
                i = eol < 0 ? n : eol;
                continue;
            }
            if (c == '/' && i + 1 < n && text[i + 1] == '*')
            {
                int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                end = end < 0 ? n : end + 2;
                if (HasNewline(text, i, end)) result.Add(new NewFolding(i, end) { Name = "/* … */" });
                i = end;
                continue;
            }
            // strings
            if (c == '"' || c == '\'' || c == '`')
            {
                i = SkipString(text, i, c);
                continue;
            }
            // #region
            if (csharpRegions && c == '#' && IsLineStart(text, i))
            {
                int eol = text.IndexOf('\n', i);
                if (eol < 0) eol = n;
                string directive = text[i..eol].Trim();
                if (directive.StartsWith("#region")) regions.Push((i, directive));
                else if (directive.StartsWith("#endregion") && regions.Count > 0)
                {
                    var (start, name) = regions.Pop();
                    result.Add(new NewFolding(start, eol) { Name = name });
                }
                i = eol;
                continue;
            }
            if (c == '{') stack.Push(i);
            else if (c == '}' && stack.Count > 0)
            {
                int start = stack.Pop();
                if (HasNewline(text, start, i)) result.Add(new NewFolding(start, i + 1));
            }
            i++;
        }
        return Sorted(result);
    }

    // ------------------------------------------------------------------ Lua / Luau

    private static readonly HashSet<string> LuaOpeners = new() { "function", "if", "do", "repeat" };

    public static IEnumerable<NewFolding> Lua(ITextSource source)
    {
        string text = source.Text;
        var result = new List<NewFolding>();
        var stack = new Stack<(int offset, string word)>();
        int i = 0, n = text.Length;
        // "while x do" and "for ... do": the 'do' is the opener; remember that a loop header is pending
        // so its 'do' isn't treated as a second block.
        bool loopHeaderPending = false;
        while (i < n)
        {
            char c = text[i];
            if (c == '-' && i + 1 < n && text[i + 1] == '-')
            {
                int lvl = LongBracketLevel(text, i + 2);
                if (lvl >= 0)
                {
                    string close = "]" + new string('=', lvl) + "]";
                    int end = text.IndexOf(close, i, StringComparison.Ordinal);
                    end = end < 0 ? n : end + close.Length;
                    if (HasNewline(text, i, end)) result.Add(new NewFolding(i, end) { Name = "--[[ … ]]" });
                    i = end;
                }
                else
                {
                    int eol = text.IndexOf('\n', i);
                    i = eol < 0 ? n : eol;
                }
                continue;
            }
            if (c == '[')
            {
                int lvl = LongBracketLevel(text, i);
                if (lvl >= 0)
                {
                    string close = "]" + new string('=', lvl) + "]";
                    int end = text.IndexOf(close, i, StringComparison.Ordinal);
                    i = end < 0 ? n : end + close.Length;
                    continue;
                }
            }
            if (c == '"' || c == '\'' || c == '`') { i = SkipString(text, i, c); continue; }
            if (c == '{') { stack.Push((i, "{")); i++; continue; }
            if (c == '}')
            {
                if (stack.Count > 0 && stack.Peek().word == "{")
                {
                    var (start, _) = stack.Pop();
                    if (HasNewline(text, start, i)) result.Add(new NewFolding(start, i + 1));
                }
                i++;
                continue;
            }
            if (char.IsLetter(c) || c == '_')
            {
                int start = i;
                while (i < n && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
                // ignore member access like obj.end or obj:do
                if (start > 0 && (text[start - 1] == '.' || text[start - 1] == ':')) continue;
                string word = text[start..i];
                if (word is "while" or "for") { loopHeaderPending = true; continue; }
                if (word == "do" && loopHeaderPending) { loopHeaderPending = false; stack.Push((start, "do")); continue; }
                // Luau if-expressions ("x = if a then b else c") have no "end": only a statement-level "if" opens a block.
                if (word == "if" && !IsStatementStart(text, start)) continue;
                if (LuaOpeners.Contains(word)) { stack.Push((start, word)); continue; }
                if (word is "end" or "until")
                {
                    // pop until we find a keyword opener (skip unbalanced '{')
                    while (stack.Count > 0 && stack.Peek().word == "{") stack.Pop();
                    if (stack.Count > 0)
                    {
                        var (open, _) = stack.Pop();
                        int foldStart = EndOfLine(text, open);
                        if (foldStart < start && HasNewline(text, open, start))
                            result.Add(new NewFolding(foldStart, i) { Name = "…" });
                    }
                }
                continue;
            }
            i++;
        }
        return Sorted(result);
    }

    /// <summary>True when the word at <paramref name="i"/> starts a statement (line start, or after then/do/else/;).</summary>
    private static bool IsStatementStart(string text, int i)
    {
        int lineStart = text.LastIndexOf('\n', Math.Max(0, i - 1)) + 1;
        string before = text[lineStart..i].TrimEnd();
        return before.Length == 0 || before.EndsWith(';') || Regex.IsMatch(before, @"\b(then|do|else)$");
    }

    /// <summary>At text[i] == '[', returns the level of a long bracket ([[ = 0, [=[ = 1), or -1.</summary>
    private static int LongBracketLevel(string text, int i)
    {
        if (i >= text.Length || text[i] != '[') return -1;
        int j = i + 1, level = 0;
        while (j < text.Length && text[j] == '=') { level++; j++; }
        return j < text.Length && text[j] == '[' ? level : -1;
    }

    // ------------------------------------------------------------------ HTML / XML

    private static readonly HashSet<string> VoidElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr", "!doctype",
    };

    [GeneratedRegex(@"<!--.*?-->|<(?<close>/)?(?<name>[\w:.\-!]+)[^>]*?(?<self>/)?>", RegexOptions.Singleline)]
    private static partial Regex TagRegex();

    public static IEnumerable<NewFolding> Markup(ITextSource source)
    {
        string text = source.Text;
        var result = new List<NewFolding>();
        var stack = new List<(string name, int offset)>();
        foreach (Match m in TagRegex().Matches(text))
        {
            if (m.Value.StartsWith("<!--"))
            {
                if (HasNewline(text, m.Index, m.Index + m.Length))
                    result.Add(new NewFolding(m.Index, m.Index + m.Length) { Name = "<!-- … -->" });
                continue;
            }
            string name = m.Groups["name"].Value;
            if (m.Groups["self"].Success || VoidElements.Contains(name)) continue;
            if (!m.Groups["close"].Success)
            {
                stack.Add((name, m.Index));
                continue;
            }
            int idx = stack.FindLastIndex(t => t.name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) continue;
            var (n, start) = stack[idx];
            stack.RemoveRange(idx, stack.Count - idx);
            int end = m.Index + m.Length;
            if (HasNewline(text, start, end)) result.Add(new NewFolding(start, end) { Name = $"<{n}>…</{n}>" });
        }
        return Sorted(result);
    }

    // ------------------------------------------------------------------ Markdown: headings + code fences

    public static IEnumerable<NewFolding> Markdown(ITextSource source)
    {
        string text = source.Text;
        var result = new List<NewFolding>();
        var headings = new List<(int level, int lineEnd, string title)>();
        int offset = 0;
        int fenceStart = -1;
        int lastContentEnd = 0;

        foreach (var raw in text.Split('\n'))
        {
            int lineEnd = offset + raw.Length;
            string line = raw.TrimEnd('\r');
            string trimmed = line.TrimStart();
            int contentEnd = offset + line.Length;

            if (trimmed.StartsWith("```") || trimmed.StartsWith("~~~"))
            {
                if (fenceStart < 0) fenceStart = offset;
                else
                {
                    result.Add(new NewFolding(EndOfLine(text, fenceStart), contentEnd) { Name = "…" });
                    fenceStart = -1;
                }
            }
            else if (fenceStart < 0 && line.StartsWith('#'))
            {
                int level = line.TakeWhile(ch => ch == '#').Count();
                if (level <= 6 && line.Length > level && line[level] == ' ')
                {
                    // close every open heading of the same or deeper level
                    for (int h = headings.Count - 1; h >= 0; h--)
                    {
                        if (headings[h].level < level) break;
                        if (lastContentEnd > headings[h].lineEnd)
                            result.Add(new NewFolding(headings[h].lineEnd, lastContentEnd) { Name = "…" });
                        headings.RemoveAt(h);
                    }
                    headings.Add((level, contentEnd, line));
                }
            }
            if (line.Trim().Length > 0) lastContentEnd = contentEnd;
            offset = lineEnd + 1;
        }
        foreach (var h in headings)
            if (lastContentEnd > h.lineEnd) result.Add(new NewFolding(h.lineEnd, lastContentEnd) { Name = "…" });
        return Sorted(result);
    }

    // ------------------------------------------------------------------ helpers

    private static int SkipString(string text, int i, char quote)
    {
        int j = i + 1;
        while (j < text.Length)
        {
            char c = text[j];
            if (c == '\\') { j += 2; continue; }
            if (c == quote) return j + 1;
            if (c == '\n' && quote != '`') return j; // unterminated string: stop at end of line
            j++;
        }
        return text.Length;
    }

    private static bool HasNewline(string text, int start, int end)
    {
        end = Math.Min(end, text.Length);
        return start < end && text.IndexOf('\n', start, end - start) >= 0;
    }

    private static int EndOfLine(string text, int offset)
    {
        int eol = text.IndexOf('\n', offset);
        if (eol < 0) return text.Length;
        return eol > 0 && text[eol - 1] == '\r' ? eol - 1 : eol;
    }

    private static bool IsLineStart(string text, int i)
    {
        for (int j = i - 1; j >= 0; j--)
        {
            if (text[j] == '\n') return true;
            if (!char.IsWhiteSpace(text[j])) return false;
        }
        return true;
    }
}
