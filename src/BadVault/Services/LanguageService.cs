using System.IO;
using System.Reflection;
using System.Xml;
using System.Xml.Linq;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;

namespace BadVault.Services;

/// <summary>Describes one language BadVault knows about.</summary>
public sealed record LanguageInfo(
    string Id,              // "lua"
    string DisplayName,     // "Lua"
    string? Highlighting,   // name of the .xshd definition, null = plain text
    string? LineComment,    // "--"
    string? BlockStart,     // "<!--"
    string? BlockEnd,       // "-->"
    string Glyph,           // icon in the file tree, from Icons
    string Color);          // icon tint

/// <summary>
/// Maps file extensions to languages and loads the syntax highlighting definitions
/// embedded under /Highlighting.
/// </summary>
public static class LanguageService
{
    public static readonly LanguageInfo PlainText = new("text", "Plain Text", null, null, null, null, Icons.File, "#8B94A9");

    private static readonly Dictionary<string, LanguageInfo> ByExtension = new(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<LanguageInfo> All { get; }

    static LanguageService()
    {
        var md = new LanguageInfo("markdown", "Markdown", "Markdown", null, "<!--", "-->", Icons.Note, "#A78BFA");
        var cs = new LanguageInfo("csharp", "C#", "C#", "//", "/*", "*/", Icons.LangCsharp, "#86EFAC");
        var lua = new LanguageInfo("lua", "Lua", "Lua", "--", "--[[", "]]", Icons.LangLua, "#7DD3FC");
        var luau = new LanguageInfo("luau", "Luau", "Luau", "--", "--[[", "]]", Icons.LangLuau, "#60A5FA");
        var html = new LanguageInfo("html", "HTML", "HTML", null, "<!--", "-->", Icons.LangHtml, "#F87171");
        var css = new LanguageInfo("css", "CSS", "CSS", null, "/*", "*/", Icons.LangCss, "#F0ABFC");
        var js = new LanguageInfo("javascript", "JavaScript", "JavaScript", "//", "/*", "*/", Icons.LangJavascript, "#FCD34D");
        var json = new LanguageInfo("json", "JSON", "JSON", "//", "/*", "*/", Icons.LangJson, "#FCD34D");
        var xml = new LanguageInfo("xml", "XML", "XML", null, "<!--", "-->", Icons.LangXml, "#FDBA74");
        var txt = PlainText;

        All = new[] { md, cs, lua, luau, html, css, js, json, xml, txt };

        void Map(LanguageInfo l, params string[] exts) { foreach (var e in exts) ByExtension[e] = l; }
        Map(md, ".md", ".markdown");
        Map(cs, ".cs", ".csx");
        Map(lua, ".lua");
        Map(luau, ".luau");
        Map(html, ".html", ".htm", ".xhtml");
        Map(css, ".css", ".scss", ".less");
        Map(js, ".js", ".mjs", ".cjs", ".ts");
        Map(json, ".json", ".jsonc");
        Map(xml, ".xml", ".xaml", ".csproj", ".props", ".targets", ".svg", ".config", ".resx", ".xshd");
        Map(txt, ".txt", ".log", ".ini", ".cfg", ".toml", ".yml", ".yaml", ".gitignore", ".editorconfig");
    }

    public static LanguageInfo FromPath(string path) =>
        ByExtension.TryGetValue(Path.GetExtension(path), out var lang) ? lang : PlainText;

    public static LanguageInfo FromId(string id) =>
        All.FirstOrDefault(l => l.Id == id) ?? PlainText;

    /// <summary>Extensions BadVault will happily open as text.</summary>
    public static bool IsTextFile(string path) =>
        ByExtension.ContainsKey(Path.GetExtension(path)) || Path.GetExtension(path).Length == 0;

    public static bool IsMarkdown(string path) => FromPath(path).Id == "markdown";

    private static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".svg", ".ico" };
    public static bool IsImage(string path) => ImageExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public static IHighlightingDefinition? GetHighlighting(LanguageInfo lang) =>
        lang.Highlighting is null ? null : HighlightingManager.Instance.GetDefinition(lang.Highlighting);

    /// <summary>
    /// Registers our definitions, replacing AvalonEdit's built-in ones. With <paramref name="syntaxColors"/>
    /// (from the current theme) every &lt;Color name="X"&gt; in the .xshd files gets that theme's colour for X,
    /// so one set of grammar files serves every theme. Calling it again re-registers (theme switch).
    /// Order matters: HTML imports JavaScript and CSS, so those load first.
    /// </summary>
    public static void RegisterHighlighting(IReadOnlyDictionary<string, Rgba>? syntaxColors = null)
    {
        string[] files = { "CSS", "JavaScript", "HTML", "CSharp", "Lua", "Luau", "JSON", "XML", "Markdown" };
        var asm = Assembly.GetExecutingAssembly();
        XNamespace ns = "http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008";
        foreach (var file in files)
        {
            string resource = $"BadVault.Highlighting.{file}.xshd";
            using var stream = asm.GetManifestResourceStream(resource)
                ?? throw new InvalidOperationException($"Missing embedded resource {resource}");
            var doc = XDocument.Load(stream);
            if (syntaxColors is not null)
            {
                foreach (var color in doc.Descendants(ns + "Color"))
                {
                    if (color.Attribute("name")?.Value is { } name && syntaxColors.TryGetValue(name, out var c))
                        color.SetAttributeValue("foreground", c.ToHex());
                }
            }
            using var reader = doc.CreateReader();
            var xshd = HighlightingLoader.LoadXshd(reader);
            var definition = HighlightingLoader.Load(xshd, HighlightingManager.Instance);
            var extensions = xshd.Extensions.ToArray();
            HighlightingManager.Instance.RegisterHighlighting(xshd.Name, extensions, definition);
        }
    }
}
