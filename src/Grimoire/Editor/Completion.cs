using System.Windows.Media;
using System.Text.RegularExpressions;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;

namespace Grimoire.Editor;

public enum CompletionKind { Keyword, Builtin, Member, Snippet, Word, Tag }

/// <summary>One entry in the autocomplete popup.</summary>
public sealed class CompletionItem : ICompletionData
{
    public CompletionItem(string text, CompletionKind kind, string? description = null, string? insertText = null)
    {
        Text = text;
        Kind = kind;
        Description = description ?? kind.ToString().ToLowerInvariant();
        InsertText = insertText ?? text;
    }

    public string Text { get; }
    public CompletionKind Kind { get; }
    public string InsertText { get; }
    public ImageSource? Image => null;
    public object Content => $"{KindIcon}  {Text}";
    public object Description { get; }
    public double Priority => Kind switch { CompletionKind.Snippet => 2, CompletionKind.Keyword => 1, _ => 0 };

    private string KindIcon => Kind switch
    {
        CompletionKind.Keyword => "◆",
        CompletionKind.Builtin => "ƒ",
        CompletionKind.Member => "•",
        CompletionKind.Snippet => "✦",
        CompletionKind.Tag => "<>",
        _ => "·",
    };

    /// <summary>
    /// Inserts the text. Snippets may contain "$0" (caret position) and "\n" (newline, re-indented to the current line).
    /// </summary>
    public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs)
    {
        var doc = textArea.Document;
        var line = doc.GetLineByOffset(completionSegment.Offset);
        string indent = doc.GetText(line.Offset, line.Length);
        indent = indent[..(indent.Length - indent.TrimStart().Length)];
        string unit = textArea.Options.IndentationString;

        string text = InsertText.Replace("\t", unit).Replace("\n", "\n" + indent);
        int caret = text.IndexOf("$0", StringComparison.Ordinal);
        text = text.Replace("$0", "");
        doc.Replace(completionSegment, text);
        if (caret >= 0) textArea.Caret.Offset = completionSegment.Offset + caret;
    }
}

/// <summary>
/// Knows which words to offer for each language: keywords, library functions,
/// "string." style members, snippets, plus every word already in the document.
/// </summary>
public static partial class CompletionProvider
{
    private static readonly string[] LuaKeywords =
        "and break do else elseif end false for function if in local nil not or repeat return then true until while goto self".Split(' ');

    private static readonly string[] LuauExtraKeywords = "continue export type typeof".Split(' ');

    private static readonly string[] LuaBuiltins =
        ("print pairs ipairs next select type tostring tonumber setmetatable getmetatable rawget rawset rawequal rawlen " +
         "assert error pcall xpcall require unpack collectgarbage dofile load loadfile loadstring _G _VERSION " +
         "string table math os io coroutine debug utf8").Split(' ');

    private static readonly string[] RobloxGlobals =
        ("game workspace script plugin shared task buffer bit32 tick time wait delay spawn warn typeof " +
         "Instance Vector3 Vector2 CFrame Color3 UDim UDim2 Enum BrickColor TweenInfo Ray RaycastParams OverlapParams " +
         "NumberRange NumberSequence NumberSequenceKeypoint ColorSequence ColorSequenceKeypoint Region3 Rect " +
         "PhysicalProperties DateTime Random Font " +
         "Players ReplicatedStorage ReplicatedFirst ServerScriptService ServerStorage StarterGui StarterPack StarterPlayer " +
         "TweenService RunService UserInputService HttpService DataStoreService Lighting SoundService CollectionService " +
         "ContextActionService PathfindingService Debris TextChatService MarketplaceService TeleportService GuiService " +
         "LocalPlayer Character Humanoid HumanoidRootPart PlayerGui Backpack Parent Name ClassName " +
         "GetService FindFirstChild FindFirstChildOfClass FindFirstChildWhichIsA FindFirstAncestor WaitForChild " +
         "GetChildren GetDescendants Clone Destroy ClearAllChildren IsA IsDescendantOf GetAttribute SetAttribute " +
         "Connect Once Wait Disconnect Fire FireServer FireClient FireAllClients InvokeServer InvokeClient " +
         "OnServerEvent OnClientEvent OnServerInvoke OnClientInvoke Changed GetPropertyChangedSignal " +
         "PlayerAdded PlayerRemoving CharacterAdded Touched Heartbeat RenderStepped Stepped InputBegan InputEnded " +
         "RemoteEvent RemoteFunction BindableEvent ModuleScript LocalScript Script Part Model Folder " +
         "Position Size Anchored CanCollide Transparency Color Material Velocity AssemblyLinearVelocity " +
         "MoveTo Health MaxHealth WalkSpeed JumpPower PrimaryPart PivotTo GetPivot").Split(' ');

    private static readonly Dictionary<string, string[]> LuaMembers = new()
    {
        ["string"] = "byte char find format gmatch gsub len lower match rep reverse sub upper split pack unpack".Split(' '),
        ["table"] = "concat insert move pack remove sort unpack clear clone create find freeze isfrozen".Split(' '),
        ["math"] = "abs ceil clamp cos deg exp floor fmod huge log max min modf noise pi pow rad random randomseed round sign sin sqrt tan".Split(' '),
        ["os"] = "clock date difftime time getenv exit remove rename".Split(' '),
        ["coroutine"] = "create isyieldable resume running status wrap yield close".Split(' '),
        ["task"] = "spawn defer delay wait cancel synchronize desynchronize".Split(' '),
        ["io"] = "open close read write lines input output".Split(' '),
        ["utf8"] = "char charpattern codepoint codes len offset".Split(' '),
        ["Vector3"] = "new zero one xAxis yAxis zAxis".Split(' '),
        ["CFrame"] = "new lookAt Angles fromEulerAnglesXYZ fromOrientation fromAxisAngle identity".Split(' '),
        ["Color3"] = "new fromRGB fromHSV fromHex".Split(' '),
        ["UDim2"] = "new fromScale fromOffset".Split(' '),
        ["Instance"] = "new".Split(' '),
        ["TweenInfo"] = "new".Split(' '),
        ["game"] = "GetService Players Workspace ReplicatedStorage Lighting".Split(' '),
    };

    private static readonly string[] CSharpKeywords =
        ("abstract as async await base bool break byte case catch char checked class const continue decimal default " +
         "delegate do double else enum event explicit extern false finally fixed float for foreach goto if implicit in " +
         "int interface internal is lock long namespace new null object operator out override params private protected " +
         "public readonly record ref required return sbyte sealed short sizeof stackalloc static string struct switch " +
         "this throw true try typeof uint ulong unchecked unsafe ushort using var virtual void volatile while yield get set init nameof").Split(' ');

    private static readonly string[] CSharpBuiltins =
        ("Console WriteLine ReadLine Write Math String StringBuilder List Dictionary HashSet Queue Stack Task Thread " +
         "DateTime TimeSpan Guid Exception ArgumentException InvalidOperationException NotImplementedException " +
         "File Directory Path Environment Enumerable Select Where First FirstOrDefault Any All Count Sum OrderBy " +
         "OrderByDescending GroupBy ToList ToArray ToDictionary Contains Add Remove Clear Length Format Join Split " +
         "Trim Replace Substring IndexOf StartsWith EndsWith IsNullOrEmpty IsNullOrWhiteSpace Parse TryParse " +
         "IEnumerable IList ICollection IDisposable Action Func EventHandler EventArgs Debug Random Regex " +
         "MonoBehaviour GameObject Transform Vector3 Vector2 Quaternion Debug Start Update Awake Time deltaTime").Split(' ');

    private static readonly string[] HtmlTags =
        ("html head body title meta link script style div span p a img ul ol li table thead tbody tr th td form input " +
         "button label select option textarea h1 h2 h3 h4 h5 h6 header footer nav main section article aside figure " +
         "figcaption canvas svg video audio source iframe br hr strong em code pre blockquote small template slot dialog details summary").Split(' ');

    private static readonly string[] HtmlAttributes =
        ("id class style href src alt title type name value placeholder rel charset content width height lang " +
         "onclick onload onchange oninput disabled checked readonly required target action method for data-").Split(' ');

    private static readonly string[] CssWords =
        ("display flex grid block inline none position absolute relative fixed sticky top left right bottom margin " +
         "padding border border-radius background background-color color font-size font-family font-weight width height " +
         "max-width min-width max-height overflow hidden auto justify-content align-items gap transition transform opacity " +
         "box-shadow cursor pointer z-index text-align center line-height grid-template-columns var calc rgba").Split(' ');

    private static readonly string[] JsWords =
        ("const let var function return if else for while switch case break continue class extends new this " +
         "async await try catch finally throw import export default from typeof instanceof null undefined true false " +
         "console log document window querySelector querySelectorAll getElementById addEventListener " +
         "createElement appendChild innerHTML textContent classList setTimeout setInterval fetch then JSON stringify parse " +
         "map filter reduce forEach push length Promise Object keys values entries Array Math").Split(' ');

    private static readonly Dictionary<string, (string trigger, string desc, string body)[]> Snippets = new()
    {
        ["lua"] = LuaSnippets(),
        ["luau"] = LuaSnippets().Concat(new[]
        {
            ("service", "local X = game:GetService(\"X\")", "local $0 = game:GetService(\"\")"),
            ("connect", ":Connect(function() … end)", ":Connect(function()\n\t$0\nend)"),
            ("remote", "RemoteEvent.OnServerEvent handler", "OnServerEvent:Connect(function(player$0)\n\t\nend)"),
            ("module", "ModuleScript skeleton", "local Module = {}\n\n$0\n\nreturn Module"),
            ("playeradded", "Players.PlayerAdded handler", "game:GetService(\"Players\").PlayerAdded:Connect(function(player)\n\t$0\nend)"),
        }).ToArray(),
        ["csharp"] = new[]
        {
            ("cw", "Console.WriteLine", "Console.WriteLine($0);"),
            ("prop", "auto property", "public $0 Name { get; set; }"),
            ("if", "if statement", "if ($0)\n{\n\t\n}"),
            ("for", "for loop", "for (int i = 0; i < $0; i++)\n{\n\t\n}"),
            ("foreach", "foreach loop", "foreach (var item in $0)\n{\n\t\n}"),
            ("try", "try / catch", "try\n{\n\t$0\n}\ncatch (Exception ex)\n{\n\t\n}"),
            ("class", "class", "public class $0\n{\n\t\n}"),
            ("method", "method", "public void $0()\n{\n\t\n}"),
            ("switch", "switch statement", "switch ($0)\n{\n\tcase :\n\t\tbreak;\n\tdefault:\n\t\tbreak;\n}"),
        },
        ["html"] = new[]
        {
            ("html5", "HTML5 boilerplate", "<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n\t<meta charset=\"utf-8\">\n\t<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n\t<title>$0</title>\n\t<link rel=\"stylesheet\" href=\"style.css\">\n</head>\n<body>\n\t\n\t<script src=\"script.js\"></script>\n</body>\n</html>"),
            ("link", "stylesheet link", "<link rel=\"stylesheet\" href=\"$0\">"),
            ("script", "script tag", "<script src=\"$0\"></script>"),
            ("a", "anchor", "<a href=\"$0\"></a>"),
            ("img", "image", "<img src=\"$0\" alt=\"\">"),
        },
        ["markdown"] = new[]
        {
            ("table", "table", "| $0 | Column |\n| --- | --- |\n|  |  |"),
            ("code", "code block", "```$0\n\n```"),
            ("task", "task", "- [ ] $0"),
            ("callout", "callout", "> [!note] $0\n> "),
            ("link", "wiki link", "[[$0]]"),
            ("details", "collapsible section", "<details>\n<summary>$0</summary>\n\n</details>"),
        },
    };

    private static (string, string, string)[] LuaSnippets() => new[]
    {
        ("function", "function … end", "function $0()\n\t\nend"),
        ("lfunction", "local function … end", "local function $0()\n\t\nend"),
        ("if", "if … then … end", "if $0 then\n\t\nend"),
        ("ifelse", "if … else … end", "if $0 then\n\t\nelse\n\t\nend"),
        ("fori", "numeric for", "for i = 1, $0 do\n\t\nend"),
        ("forp", "for k, v in pairs", "for key, value in pairs($0) do\n\t\nend"),
        ("foripairs", "for i, v in ipairs", "for index, value in ipairs($0) do\n\t\nend"),
        ("while", "while … do … end", "while $0 do\n\t\nend"),
        ("repeat", "repeat … until", "repeat\n\t$0\nuntil "),
        ("pcall", "protected call", "local ok, err = pcall(function()\n\t$0\nend)"),
    };

    [GeneratedRegex(@"[\p{L}_][\p{L}\p{N}_]{2,}")]
    private static partial Regex WordRegex();

    /// <summary>Items for a plain identifier being typed.</summary>
    public static List<ICompletionData> ForWord(string languageId, string documentText, string currentWord)
    {
        var items = new Dictionary<string, CompletionItem>(StringComparer.Ordinal);
        void Add(IEnumerable<string> words, CompletionKind kind)
        {
            foreach (var w in words)
                if (w.Length > 0) items.TryAdd(w, new CompletionItem(w, kind));
        }

        if (Snippets.TryGetValue(languageId, out var snippets))
            foreach (var (trigger, desc, body) in snippets)
                items[trigger + " ✦"] = new CompletionItem(trigger, CompletionKind.Snippet, desc, body);

        switch (languageId)
        {
            case "lua":
                Add(LuaKeywords, CompletionKind.Keyword);
                Add(LuaBuiltins, CompletionKind.Builtin);
                break;
            case "luau":
                Add(LuaKeywords.Concat(LuauExtraKeywords), CompletionKind.Keyword);
                Add(LuaBuiltins, CompletionKind.Builtin);
                Add(RobloxGlobals, CompletionKind.Builtin);
                break;
            case "csharp":
                Add(CSharpKeywords, CompletionKind.Keyword);
                Add(CSharpBuiltins, CompletionKind.Builtin);
                break;
            case "html":
                Add(HtmlAttributes, CompletionKind.Member);
                Add(CssWords, CompletionKind.Member);
                Add(JsWords, CompletionKind.Keyword);
                break;
            case "css":
                Add(CssWords, CompletionKind.Member);
                break;
            case "javascript":
                Add(JsWords, CompletionKind.Keyword);
                break;
        }

        // Every word already in the file. The most useful completion source there is.
        foreach (Match m in WordRegex().Matches(documentText))
            if (m.Value != currentWord) items.TryAdd(m.Value, new CompletionItem(m.Value, CompletionKind.Word, "in this file"));

        return items.Values.OrderBy(i => i.Text, StringComparer.OrdinalIgnoreCase).Cast<ICompletionData>().ToList();
    }

    /// <summary>Items after "lib." / "obj:" in Lua/Luau, or null if we know nothing about that name.</summary>
    public static List<ICompletionData>? ForMember(string languageId, string owner)
    {
        if (languageId is not ("lua" or "luau")) return null;
        if (!LuaMembers.TryGetValue(owner, out var members)) return null;
        return members.Select(m => (ICompletionData)new CompletionItem(m, CompletionKind.Member, $"{owner}.{m}")).ToList();
    }

    public static List<ICompletionData> HtmlTagList() =>
        HtmlTags.Select(t => (ICompletionData)new CompletionItem(t, CompletionKind.Tag, $"<{t}>")).ToList();
}
