using System.Text.RegularExpressions;

namespace BadVault.Editor;

public sealed record OutlineItem(string Title, int Line, int Level, string Glyph)
{
    public double Indent => Level * 12;
}

/// <summary>
/// Builds the "Outline" panel: headings for markdown, classes/methods for C#,
/// functions for Lua/Luau/JS, headings and ids for HTML. Regex-based on purpose.
/// </summary>
public static partial class OutlineProvider
{
    private const string GlyphHeading = Icons.Heading;
    private const string GlyphClass = Icons.CodeClass;
    private const string GlyphMethod = Icons.CodeMethod;
    private const string GlyphFunction = Icons.CodeFunction;

    public static List<OutlineItem> Build(string languageId, string text) => languageId switch
    {
        "markdown" => Markdown(text),
        "csharp" => CSharp(text),
        "lua" or "luau" => Lua(text),
        "javascript" => JavaScript(text),
        "html" => Html(text),
        _ => new List<OutlineItem>(),
    };

    private static IEnumerable<(string line, int number)> Lines(string text)
    {
        int n = 0;
        foreach (var l in text.Split('\n')) yield return (l.TrimEnd('\r'), ++n);
    }

    private static List<OutlineItem> Markdown(string text)
    {
        var list = new List<OutlineItem>();
        bool fence = false;
        foreach (var (line, no) in Lines(text))
        {
            var t = line.TrimStart();
            if (t.StartsWith("```") || t.StartsWith("~~~")) { fence = !fence; continue; }
            if (fence) continue;
            var m = MdHeading().Match(line);
            if (m.Success) list.Add(new OutlineItem(m.Groups[2].Value.Trim().TrimEnd('#').Trim(), no, m.Groups[1].Length - 1, GlyphHeading));
        }
        return list;
    }

    [GeneratedRegex(@"^(#{1,6})\s+(.+)$")]
    private static partial Regex MdHeading();

    [GeneratedRegex(@"^\s*(?:(?:public|private|protected|internal|static|sealed|abstract|partial|readonly|file|unsafe|ref)\s+)*(class|struct|interface|enum|record(?:\s+struct|\s+class)?)\s+(\w+)")]
    private static partial Regex CsType();

    [GeneratedRegex(@"^\s*(?:(?:public|private|protected|internal|static|virtual|override|abstract|async|sealed|extern|unsafe|new|partial|readonly)\s+)+[\w<>\[\],.?\s]+?\s+(\w+)\s*(?:<[^>]*>)?\s*\((?!.*;\s*$)")]
    private static partial Regex CsMethod();

    private static List<OutlineItem> CSharp(string text)
    {
        var list = new List<OutlineItem>();
        foreach (var (line, no) in Lines(text))
        {
            var t = CsType().Match(line);
            if (t.Success) { list.Add(new OutlineItem($"{t.Groups[2].Value}", no, 0, GlyphClass)); continue; }
            var m = CsMethod().Match(line);
            if (m.Success && m.Groups[1].Value is not ("if" or "while" or "for" or "switch" or "return"))
                list.Add(new OutlineItem(m.Groups[1].Value + "()", no, 1, GlyphMethod));
        }
        return list;
    }

    [GeneratedRegex(@"^\s*(local\s+)?function\s+([\w.:]+)\s*\(([^)]*)")]
    private static partial Regex LuaFunction();

    [GeneratedRegex(@"^\s*(local\s+)?([\w.:]+)\s*=\s*function\s*\(([^)]*)")]
    private static partial Regex LuaAssignedFunction();

    private static List<OutlineItem> Lua(string text)
    {
        var list = new List<OutlineItem>();
        foreach (var (line, no) in Lines(text))
        {
            var m = LuaFunction().Match(line);
            if (!m.Success) m = LuaAssignedFunction().Match(line);
            if (!m.Success) continue;
            int level = (line.Length - line.TrimStart().Length) > 0 ? 1 : 0;
            list.Add(new OutlineItem($"{m.Groups[2].Value}({m.Groups[3].Value.Trim()})", no, level, GlyphFunction));
        }
        return list;
    }

    [GeneratedRegex(@"^\s*(?:export\s+)?(?:async\s+)?(?:function\s*\*?\s*(\w+)|class\s+(\w+)|(?:const|let|var)\s+(\w+)\s*=\s*(?:async\s*)?(?:function|\([^)]*\)\s*=>|\w+\s*=>))")]
    private static partial Regex JsFunction();

    private static List<OutlineItem> JavaScript(string text)
    {
        var list = new List<OutlineItem>();
        foreach (var (line, no) in Lines(text))
        {
            var m = JsFunction().Match(line);
            if (!m.Success) continue;
            string name = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
            list.Add(new OutlineItem(name, no, m.Groups[2].Success ? 0 : 1, m.Groups[2].Success ? GlyphClass : GlyphFunction));
        }
        return list;
    }

    [GeneratedRegex(@"<h([1-6])[^>]*>(.*?)</h\1>|<(\w+)[^>]*\bid\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlItem();

    private static List<OutlineItem> Html(string text)
    {
        var list = new List<OutlineItem>();
        foreach (var (line, no) in Lines(text))
            foreach (Match m in HtmlItem().Matches(line))
            {
                if (m.Groups[1].Success)
                    list.Add(new OutlineItem(Regex.Replace(m.Groups[2].Value, "<.*?>", ""), no, int.Parse(m.Groups[1].Value) - 1, GlyphHeading));
                else
                    list.Add(new OutlineItem($"<{m.Groups[3].Value}> #{m.Groups[4].Value}", no, 0, Icons.LangHtml));
            }
        return list;
    }
}
