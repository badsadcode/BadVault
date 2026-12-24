using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Highlighting;
using Markdig;

namespace BadVault.Services;

/// <summary>
/// Turns markdown into HTML for the preview pane.
/// Markdig handles standard markdown. Before it runs we rewrite the vault-specific bits
/// ([[wiki links]], ![[embeds]], #tags), and afterwards we add callouts and syntax-coloured code blocks.
/// </summary>
public sealed partial class MarkdownRenderer
{
    /// <summary>Virtual host the preview WebView maps to the vault folder, so images load.</summary>
    public const string VaultHost = "vault.badvault";
    public const string NoteLinkPrefix = "https://badvault.note/";
    public const string TagLinkPrefix = "https://badvault.tag/";

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()       // tables, task lists, footnotes, auto ids, etc.
        .UseEmojiAndSmiley()
        .UseYamlFrontMatter()          // front matter is parsed out instead of shown as text
        .Build();

    private static string? _shell;

    private readonly VaultService _vault;

    public MarkdownRenderer(VaultService vault) => _vault = vault;

    /// <summary>The preview page skeleton (CSS + JS), loaded once per WebView.</summary>
    public static string Shell
    {
        get
        {
            if (_shell is null)
            {
                using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("BadVault.Assets.preview.html")!;
                using var r = new StreamReader(s);
                _shell = r.ReadToEnd();
            }
            return _shell;
        }
    }

    /// <summary>Base URL for relative links/images in the note at <paramref name="notePath"/>.</summary>
    public string BaseHref(string? notePath)
    {
        if (_vault.RootPath is null || notePath is null) return $"https://{VaultHost}/";
        string relDir = Path.GetDirectoryName(_vault.RelativePath(notePath)) ?? "";
        string encoded = string.Join('/', relDir.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.EscapeDataString));
        return $"https://{VaultHost}/{encoded}{(encoded.Length > 0 ? "/" : "")}";
    }

    /// <param name="notePath">Where the note is: its relative pictures are found from there.</param>
    public string Render(string markdown, string? notePath = null)
    {
        string pre = Preprocess(markdown);
        string html = Markdown.ToHtml(pre, Pipeline);
        html = CalloutRegex().Replace(html, RenderCallout);
        html = CodeBlockRegex().Replace(html, HighlightCodeBlock);
        var baseUri = new Uri(BaseHref(notePath));
        return ImageRegex().Replace(html, m => m.Groups["before"].Value + WithVersion(m.Groups["src"].Value, baseUri) + "\"");
    }

    [GeneratedRegex("(?<before><img [^>]*?src=\")(?<src>[^\"]*)\"")]
    private static partial Regex ImageRegex();

    /// <summary>
    /// The page keeps pictures it has shown, so a sketch that was drawn on would go on looking as before. With the file's
    /// time in its address, a changed picture is a new one.
    /// </summary>
    private string WithVersion(string src, Uri baseUri)
    {
        if (_vault.RootPath is not { } root || !Uri.TryCreate(baseUri, WebUtility.HtmlDecode(src), out var uri) || uri.Host != VaultHost || uri.Query.Length > 0) return src;
        try
        {
            var file = new FileInfo(Path.Combine(root, Uri.UnescapeDataString(uri.AbsolutePath).TrimStart('/')));
            return file.Exists ? $"{src}?v={file.LastWriteTimeUtc.Ticks:x}" : src;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return src; }
    }

    // ------------------------------------------------------------------ preprocessing

    private string Preprocess(string markdown)
    {
        var sb = new StringBuilder(markdown.Length + 256);
        bool inFence = false;
        foreach (var raw in markdown.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            string trimmed = line.TrimStart();
            if (trimmed.StartsWith("```") || trimmed.StartsWith("~~~")) inFence = !inFence;
            if (inFence || trimmed.StartsWith("```") || trimmed.StartsWith("~~~") || line.StartsWith("    ") && trimmed.Length > 0 && !IsListLike(trimmed))
            {
                sb.Append(line).Append('\n');
                continue;
            }
            sb.Append(TransformOutsideInlineCode(line)).Append('\n');
        }
        return sb.ToString();
    }

    private static bool IsListLike(string trimmed) =>
        trimmed.StartsWith("- ") || trimmed.StartsWith("* ") || trimmed.StartsWith("+ ") || char.IsDigit(trimmed[0]) || trimmed.StartsWith(">");

    private string TransformOutsideInlineCode(string line)
    {
        // Split on `code` spans and only touch the parts outside them.
        var parts = Regex.Split(line, "(`[^`]*`)");
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].StartsWith('`')) continue;
            string p = VaultService.WikiLinkRegex().Replace(parts[i], RenderWikiLink);
            p = VaultService.TagRegex().Replace(p, m =>
                $"<a class=\"tag\" href=\"{TagLinkPrefix}{Uri.EscapeDataString(m.Groups["tag"].Value)}\">#{WebUtility.HtmlEncode(m.Groups["tag"].Value)}</a>");
            parts[i] = p;
        }
        return string.Concat(parts);
    }

    private string RenderWikiLink(Match m)
    {
        string target = m.Groups["target"].Value.Trim();
        string heading = m.Groups["heading"].Value;
        string alias = m.Groups["alias"].Success ? m.Groups["alias"].Value : target + heading;
        bool isEmbed = m.Value.StartsWith('!');
        string? resolved = _vault.ResolveLink(target);

        if (isEmbed && resolved is not null && LanguageService.IsImage(resolved))
        {
            string url = $"https://{VaultHost}/" + string.Join('/', _vault.RelativePath(resolved)
                .Split(Path.DirectorySeparatorChar).Select(Uri.EscapeDataString));
            string width = int.TryParse(m.Groups["alias"].Value, out var w) ? $" width=\"{w}\"" : "";
            return $"<img src=\"{url}\" alt=\"{WebUtility.HtmlEncode(target)}\"{width} />";
        }

        string cls = "wikilink" + (resolved is null ? " missing" : "") + (isEmbed ? " embed" : "");
        string href = NoteLinkPrefix + Uri.EscapeDataString(target) + (heading.Length > 0 ? "#" + Uri.EscapeDataString(heading[1..]) : "");
        return $"<a class=\"{cls}\" href=\"{href}\">{WebUtility.HtmlEncode(alias)}</a>";
    }

    // ------------------------------------------------------------------ post-processing

    // Obsidian/GitHub style callouts:  > [!tip] Optional title
    [GeneratedRegex(@"<blockquote>\s*<p>\[!(?<type>\w+)\][+-]?[ \t]*(?<title>[^\n<]*)(\n|(?=</p>))", RegexOptions.IgnoreCase)]
    private static partial Regex CalloutRegex();

    private static readonly Dictionary<string, string> CalloutIcons = new(StringComparer.OrdinalIgnoreCase)
    {
        ["note"] = "📝", ["info"] = "ℹ️", ["tip"] = "💡", ["hint"] = "💡", ["important"] = "❗", ["warning"] = "⚠️",
        ["caution"] = "⚠️", ["danger"] = "🔥", ["bug"] = "🐛", ["example"] = "🧪", ["quote"] = "💬", ["todo"] = "☑️",
        ["success"] = "✅", ["question"] = "❓", ["abstract"] = "📋", ["idea"] = "🧠",
    };

    private static string RenderCallout(Match m)
    {
        string type = m.Groups["type"].Value.ToLowerInvariant();
        string title = m.Groups["title"].Value.Trim();
        if (title.Length == 0) title = char.ToUpperInvariant(type[0]) + type[1..];
        string icon = CalloutIcons.TryGetValue(type, out var i) ? i : "📌";
        return $"<blockquote class=\"callout callout-{type}\"><div class=\"callout-title\">{icon} {title}</div><p>";
    }

    [GeneratedRegex("<pre><code class=\"language-(?<lang>[^\"]+)\">(?<code>.*?)</code></pre>", RegexOptions.Singleline)]
    private static partial Regex CodeBlockRegex();

    private static readonly Dictionary<string, string> FenceAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["cs"] = "C#", ["csharp"] = "C#", ["c#"] = "C#", ["lua"] = "Lua", ["luau"] = "Luau", ["html"] = "HTML",
        ["xml"] = "XML", ["xaml"] = "XML", ["js"] = "JavaScript", ["javascript"] = "JavaScript", ["ts"] = "JavaScript",
        ["typescript"] = "JavaScript", ["css"] = "CSS", ["json"] = "JSON", ["md"] = "Markdown", ["markdown"] = "Markdown",
    };

    private static string HighlightCodeBlock(Match m)
    {
        string lang = m.Groups["lang"].Value;
        if (!FenceAliases.TryGetValue(lang, out var defName)) return m.Value;
        var def = HighlightingManager.Instance.GetDefinition(defName);
        if (def is null) return m.Value;

        string code = WebUtility.HtmlDecode(m.Groups["code"].Value).TrimEnd('\n');
        try
        {
            var doc = new TextDocument(code);
            var highlighter = new DocumentHighlighter(doc, def);
            var options = new HtmlOptions { TabSize = 4 };
            var sb = new StringBuilder();
            sb.Append($"<pre class=\"hl\" data-lang=\"{WebUtility.HtmlEncode(lang)}\"><code>");
            for (int line = 1; line <= doc.LineCount; line++)
            {
                sb.Append(highlighter.HighlightLine(line).ToHtml(options));
                if (line < doc.LineCount) sb.Append('\n');
            }
            sb.Append("</code></pre>");
            return sb.ToString();
        }
        catch
        {
            return m.Value; // never let colouring break the preview
        }
    }

    // ------------------------------------------------------------------ task list toggling

    [GeneratedRegex(@"^(\s*(?:[-*+]|\d+[.)])\s+\[)([ xX])(\])", RegexOptions.Multiline)]
    private static partial Regex TaskRegex();

    /// <summary>
    /// Finds the n-th task checkbox (0-based, in document order, skipping code fences)
    /// and returns the offset of its [ ]/[x] character, or -1.
    /// </summary>
    public static int FindTaskMarkerOffset(string markdown, int index)
    {
        int offset = 0, count = 0;
        bool inFence = false;
        foreach (var raw in markdown.Split('\n'))
        {
            string trimmed = raw.TrimStart();
            if (trimmed.StartsWith("```") || trimmed.StartsWith("~~~")) inFence = !inFence;
            else if (!inFence)
            {
                var m = TaskRegex().Match(raw);
                if (m.Success)
                {
                    if (count == index) return offset + m.Groups[2].Index;
                    count++;
                }
            }
            offset += raw.Length + 1;
        }
        return -1;
    }
}
