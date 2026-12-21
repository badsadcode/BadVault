using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Document;
using BadVault.Services;

namespace BadVault.Editor;

/// <summary>
/// All the "smart" editing behaviour for one TextEditor: auto-closing pairs, smart Enter,
/// markdown list continuation, autocomplete, comment toggling, line moves and friends.
/// The view creates one per document. Nothing in here knows about view models.
/// </summary>
public sealed partial class EditorController
{
    private readonly TextEditor _editor;
    private readonly LanguageInfo _lang;
    private readonly AppSettings _settings;
    private readonly Func<IEnumerable<string>> _noteNames;
    private readonly Func<IEnumerable<string>> _tagNames;
    private CompletionWindow? _completion;

    private TextDocument Doc => _editor.Document;
    private bool IsMarkdown => _lang.Id == "markdown";
    private bool IsLua => _lang.Id is "lua" or "luau";
    private bool IsMarkup => _lang.Id is "html" or "xml";
    private string IndentUnit => _editor.Options.IndentationString;

    public EditorController(TextEditor editor, LanguageInfo lang, AppSettings settings,
        Func<IEnumerable<string>> noteNames, Func<IEnumerable<string>> tagNames)
    {
        _editor = editor;
        _lang = lang;
        _settings = settings;
        _noteNames = noteNames;
        _tagNames = tagNames;

        editor.TextArea.TextEntering += OnTextEntering;
        editor.TextArea.TextEntered += OnTextEntered;
        editor.TextArea.PreviewKeyDown += OnPreviewKeyDown;
        editor.TextArea.Caret.PositionChanged += OnCaretMoved;
    }

    public LanguageInfo Language => _lang;

    private void OnCaretMoved(object? sender, EventArgs e)
    {
        // Leaving the line we auto-dedented makes the dedent final.
        if (_dedentedLine != -1 && _editor.TextArea.Caret.Line != _dedentedLine) _dedentedLine = -1;
    }

    /// <summary>Unhooks from the editor (used when a file is renamed to a different language).</summary>
    public void Detach()
    {
        _editor.TextArea.TextEntering -= OnTextEntering;
        _editor.TextArea.TextEntered -= OnTextEntered;
        _editor.TextArea.PreviewKeyDown -= OnPreviewKeyDown;
        _editor.TextArea.Caret.PositionChanged -= OnCaretMoved;
        _completion?.Close();
    }

    // ================================================================== typing

    private const string Openers = "([{\"'`";
    private const string Closers = ")]}\"'`";

    private void OnTextEntering(object? sender, TextCompositionEventArgs e)
    {
        if (e.Text.Length != 1) return;
        char c = e.Text[0];

        // Let the completion window accept on punctuation (e.g. typing "(" after a function name).
        if (_completion is not null && !char.IsLetterOrDigit(c) && c != '_')
            _completion.CompletionList.RequestInsertion(e);

        if (!_settings.AutoCloseBrackets) return;

        int caret = _editor.CaretOffset;
        char next = caret < Doc.TextLength ? Doc.GetCharAt(caret) : '\0';
        char prev = caret > 0 ? Doc.GetCharAt(caret - 1) : '\0';

        // Typing a closer right before the same closer: just step over it.
        if (Closers.Contains(c) && next == c && _editor.SelectionLength == 0)
        {
            bool isQuote = c is '"' or '\'' or '`';
            if (!isQuote || CountInLine(c) % 2 == 0)
            {
                _editor.CaretOffset++;
                e.Handled = true;
                return;
            }
        }

        int oi = Openers.IndexOf(c);
        if (oi < 0) return;
        char closer = Closers[oi];

        // Wrap the selection: select a word, press ( or " or ` and it gets wrapped.
        if (_editor.SelectionLength > 0 && !_editor.TextArea.Selection.IsMultiline)
        {
            string sel = _editor.SelectedText;
            int start = _editor.SelectionStart;
            Doc.Replace(start, sel.Length, c + sel + closer);
            _editor.Select(start + 1, sel.Length);
            e.Handled = true;
            return;
        }

        // Prose-friendly rules: no auto-closing apostrophes in markdown or after a letter ("don't").
        if (c == '\'' && (IsMarkdown || char.IsLetterOrDigit(prev))) return;
        if (c is '"' or '`' && char.IsLetterOrDigit(prev)) return;
        if (IsMarkdown && c == '"') return;
        if (c == '`' && !(IsMarkdown || _lang.Id is "javascript" or "luau")) return;

        // Only auto-close when the caret isn't glued to a word.
        if (next != '\0' && !char.IsWhiteSpace(next) && !Closers.Contains(next) && next != ',' && next != ';') return;

        Doc.Insert(caret, $"{c}{closer}");
        _editor.CaretOffset = caret + 1;
        e.Handled = true;
    }

    private int CountInLine(char c)
    {
        var line = Doc.GetLineByOffset(_editor.CaretOffset);
        return Doc.GetText(line.Offset, line.Length).Count(ch => ch == c);
    }

    private void OnTextEntered(object? sender, TextCompositionEventArgs e)
    {
        if (e.Text.Length != 1) return;
        char c = e.Text[0];

        if (c == '}' || (IsLua && char.IsLetter(c))) AutoDedent();
        if (c == '>' && IsMarkup) AutoCloseTag();

        if (_completion is not null || !_settings.AutoComplete) return;

        if (IsMarkdown)
        {
            // [[ → note names, # → tags
            int caret = _editor.CaretOffset;
            if (c == '[' && caret >= 2 && Doc.GetText(caret - 2, 2) == "[[")
                ShowCompletion(_noteNames().Select(n => (ICompletionData)new CompletionItem(n, CompletionKind.Word, "note", n + "]]")).ToList(), caret);
            else if (c == '#' && (caret == 1 || char.IsWhiteSpace(Doc.GetCharAt(caret - 2))))
            {
                var tags = _tagNames().Select(t => (ICompletionData)new CompletionItem(t, CompletionKind.Tag, "tag")).ToList();
                if (tags.Count > 0) ShowCompletion(tags, caret);
            }
            return;
        }

        if ((c == '.' || c == ':') && IsLua)
        {
            string owner = WordBefore(_editor.CaretOffset - 1);
            var members = CompletionProvider.ForMember(_lang.Id, owner);
            if (members is not null) ShowCompletion(members, _editor.CaretOffset);
            return;
        }

        if (c == '<' && _lang.Id == "html")
        {
            ShowCompletion(CompletionProvider.HtmlTagList(), _editor.CaretOffset);
            return;
        }

        if (char.IsLetter(c) || c == '_')
        {
            int caret = _editor.CaretOffset;
            string word = WordBefore(caret);
            if (word.Length >= 2 && !IsInCommentOrString())
                ShowCompletion(CompletionProvider.ForWord(_lang.Id, Doc.Text, word), caret - word.Length, word);
        }
    }

    public void TriggerCompletion()
    {
        int caret = _editor.CaretOffset;
        string word = WordBefore(caret);
        ShowCompletion(CompletionProvider.ForWord(_lang.Id, Doc.Text, word), caret - word.Length, word);
    }

    private void ShowCompletion(IList<ICompletionData> items, int startOffset, string? filter = null)
    {
        if (items.Count == 0) return;
        var window = new CompletionWindow(_editor.TextArea)
        {
            StartOffset = startOffset,
            Width = 300,
            Background = (System.Windows.Media.Brush)Application.Current.Resources["Bg1"],
            Foreground = (System.Windows.Media.Brush)Application.Current.Resources["Text"],
            BorderBrush = (System.Windows.Media.Brush)Application.Current.Resources["Bg4"],
            BorderThickness = new Thickness(1),
            CloseWhenCaretAtBeginning = true,
        };
        foreach (var item in items) window.CompletionList.CompletionData.Add(item);
        if (!string.IsNullOrEmpty(filter))
        {
            window.CompletionList.SelectItem(filter);
            if (window.CompletionList.ListBox is { } lb && lb.Items.Count == 0) return; // nothing matches: don't pop up
        }
        _completion = window;
        window.Closed += (_, _) => _completion = null;
        window.Show();
    }

    private string WordBefore(int offset)
    {
        int start = offset;
        while (start > 0 && IsWordChar(Doc.GetCharAt(start - 1))) start--;
        return Doc.GetText(start, offset - start);
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    /// <summary>Cheap check using the line text only, so we don't pop completions inside comments/strings.</summary>
    private bool IsInCommentOrString()
    {
        var line = Doc.GetLineByOffset(_editor.CaretOffset);
        string before = Doc.GetText(line.Offset, _editor.CaretOffset - line.Offset);
        if (_lang.LineComment is { } lc && before.Contains(lc)) return true;
        return before.Count(ch => ch == '"') % 2 == 1 || before.Count(ch => ch == '\'') % 2 == 1;
    }

    // ================================================================== indentation

    private static string LeadingWhitespace(string s) => s[..(s.Length - s.TrimStart().Length)];

    private string LineText(DocumentLine line) => Doc.GetText(line.Offset, line.Length);

    // Remembers a line we auto-dedented, so we can undo it if the "closer" turns out to be
    // the start of a longer word: "end" → "endTime", "else" → "elseif".
    private int _dedentedLine = -1;
    private string _dedentedFrom = "";

    /// <summary>After typing "}" or a Lua closer (end/else/elseif/until) on its own line, pull it back one level.</summary>
    private void AutoDedent()
    {
        var line = Doc.GetLineByOffset(_editor.CaretOffset);
        string text = LineText(line);
        string trimmed = text.Trim();
        string indent = LeadingWhitespace(text);
        bool atEnd = _editor.CaretOffset == line.EndOffset;
        bool isCloser = trimmed == "}" || (IsLua && trimmed is "end" or "else" or "elseif" or "until");

        if (_dedentedLine == line.LineNumber)
        {
            if (isCloser) return; // already dedented this one
            // The word kept going ("endTime"): put the indentation back.
            Doc.Replace(line.Offset, indent.Length, _dedentedFrom);
            _dedentedLine = -1;
            return;
        }

        if (!isCloser || !atEnd || indent.Length == 0) return;
        string target = indent.EndsWith('\t') ? indent[..^1]
            : indent.Length >= IndentUnit.Length ? indent[..^IndentUnit.Length] : "";
        Doc.Replace(line.Offset, indent.Length, target);
        _dedentedLine = line.LineNumber;
        _dedentedFrom = indent;
    }

    private static readonly HashSet<string> VoidTags = new(StringComparer.OrdinalIgnoreCase)
        { "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr" };

    [GeneratedRegex(@"<([A-Za-z][\w:.\-]*)(?:\s[^<>]*)?>$")]
    private static partial Regex OpenTagBeforeCaret();

    private void AutoCloseTag()
    {
        int caret = _editor.CaretOffset;
        var line = Doc.GetLineByOffset(caret);
        string before = Doc.GetText(line.Offset, caret - line.Offset);
        if (before.EndsWith("/>")) return;
        var m = OpenTagBeforeCaret().Match(before);
        if (!m.Success) return;
        string tag = m.Groups[1].Value;
        if (_lang.Id == "html" && VoidTags.Contains(tag)) return;
        Doc.Insert(caret, $"</{tag}>");
        _editor.CaretOffset = caret;
    }

    [GeneratedRegex(@"^(\s*)(?:([-*+])|(\d+)([.)]))(\s+\[[ xX]\])?(\s+)")]
    private static partial Regex ListItem();

    [GeneratedRegex(@"^(\s*)((?:>\s?)+)")]
    private static partial Regex QuotePrefix();

    [GeneratedRegex(@"(\bthen|\bdo|\belse|\brepeat|\bfunction\b[^()]*\([^()]*\)|[{(\[])\s*(--.*)?$")]
    private static partial Regex LuaBlockOpener();

    private bool HandleEnter()
    {
        int caret = _editor.CaretOffset;
        var line = Doc.GetLineByOffset(caret);
        string lineText = LineText(line);
        string before = lineText[..(caret - line.Offset)];
        string after = lineText[(caret - line.Offset)..];
        string indent = LeadingWhitespace(lineText);
        if (indent.Length > before.Length) indent = before; // caret inside the leading whitespace

        if (_editor.SelectionLength > 0) return false;

        // ---- Markdown: continue lists, tasks and quotes
        if (IsMarkdown)
        {
            var li = ListItem().Match(before);
            if (li.Success)
            {
                bool emptyItem = before.Trim().Length == li.Value.Trim().Length && after.Trim().Length == 0;
                if (emptyItem)
                {
                    // Enter on an empty bullet ends the list (like every good editor).
                    Doc.Replace(line.Offset, line.Length, "");
                    return true;
                }
                string marker = li.Groups[2].Success
                    ? li.Groups[2].Value
                    : (int.Parse(li.Groups[3].Value) + 1) + li.Groups[4].Value;
                string task = li.Groups[5].Success ? " [ ]" : "";
                string insert = "\n" + li.Groups[1].Value + marker + task + " ";
                Doc.Insert(caret, insert);
                _editor.CaretOffset = caret + insert.Length;
                return true;
            }
            var q = QuotePrefix().Match(before);
            if (q.Success)
            {
                if (before.Trim().Trim('>').Trim().Length == 0 && after.Trim().Length == 0)
                {
                    Doc.Replace(line.Offset, line.Length, "");
                    return true;
                }
                string insert = "\n" + q.Groups[1].Value + q.Groups[2].Value.TrimEnd() + " ";
                Doc.Insert(caret, insert);
                _editor.CaretOffset = caret + insert.Length;
                return true;
            }
            return false; // normal Enter; AvalonEdit keeps indentation
        }

        string trimmedBefore = before.TrimEnd();
        char lastChar = trimmedBefore.Length > 0 ? trimmedBefore[^1] : '\0';
        char nextChar = after.Length > 0 ? after.TrimStart().FirstOrDefault() : '\0';

        // ---- Between a pair: {|}  (|)  [|]  <div>|</div>  → expand onto three lines
        bool betweenPair = (lastChar == '{' && nextChar == '}') || (lastChar == '(' && nextChar == ')') || (lastChar == '[' && nextChar == ']')
                           || (IsMarkup && lastChar == '>' && after.TrimStart().StartsWith("</"));
        if (betweenPair)
        {
            string insert = "\n" + indent + IndentUnit;
            Doc.Replace(caret, after.Length - after.TrimStart().Length, insert + "\n" + indent);
            _editor.CaretOffset = caret + insert.Length;
            return true;
        }

        // ---- Lua: indent after block openers and add the matching "end".
        // Text after the caret may only be closing brackets, e.g. the auto-closed ")" in
        //   part.Touched:Connect(function(hit)|)   →   body on its own line, then "end)"
        string trailing = after.Trim();
        if (IsLua && LuaBlockOpener().IsMatch(trimmedBefore) && trailing.All(ch => ")]},".Contains(ch)))
        {
            string insert = "\n" + indent + IndentUnit;
            string word = Regex.Match(trimmedBefore, @"(\w+|[{(\[])\s*(--.*)?$").Groups[1].Value;
            bool ifExpression = Regex.IsMatch(trimmedBefore, @"(=|\breturn|\(|,|\{)\s*if\b"); // Luau: x = if a then …
            string? closer = ifExpression ? null : word switch
            {
                "repeat" => "until ",
                "then" or "do" => NeedsEnd(line, indent) ? "end" : null,
                "else" => null,                    // the "if" already has its end
                "{" or "(" or "[" => null,
                _ => NeedsEnd(line, indent) ? "end" : null, // function(...)
            };
            if (closer is not null || trailing.Length > 0)
                Doc.Replace(caret, after.Length, insert + "\n" + indent + (closer ?? "") + trailing);
            else
                Doc.Insert(caret, insert);
            _editor.CaretOffset = caret + insert.Length;
            return true;
        }

        // ---- Brace languages / markup: indent after an opener at end of line
        bool opener = lastChar is '{' or '(' or '[' || (IsMarkup && OpenTagBeforeCaret().IsMatch(trimmedBefore) && !trimmedBefore.EndsWith("/>"));
        if (opener && after.Trim().Length == 0)
        {
            string insert = "\n" + indent + IndentUnit;
            Doc.Insert(caret, insert);
            _editor.CaretOffset = caret + insert.Length;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Should we insert "end" after a Lua block opener? Yes unless the next non-blank line is already
    /// indented deeper (block has a body) or is an "end" at the same level.
    /// </summary>
    private bool NeedsEnd(DocumentLine line, string indent)
    {
        var next = line.NextLine;
        while (next is not null && LineText(next).Trim().Length == 0) next = next.NextLine;
        if (next is null) return true;
        string nextText = LineText(next);
        string nextIndent = LeadingWhitespace(nextText);
        if (nextIndent.Length > indent.Length) return false;
        string t = nextText.Trim();
        if (nextIndent.Length == indent.Length && (t.StartsWith("end") || t.StartsWith("until") || t.StartsWith("else"))) return false;
        return true;
    }

    // ================================================================== keyboard

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Enter && mods == ModifierKeys.None && _completion is null)
        {
            using (Doc.RunUpdate()) e.Handled = HandleEnter();
            if (e.Handled) _editor.TextArea.Caret.BringCaretToView();
            return;
        }

        // Backspace between an empty pair deletes both: (|) → |
        if (key == Key.Back && mods == ModifierKeys.None && _editor.SelectionLength == 0 && _settings.AutoCloseBrackets)
        {
            int c = _editor.CaretOffset;
            if (c > 0 && c < Doc.TextLength)
            {
                int i = Openers.IndexOf(Doc.GetCharAt(c - 1));
                if (i >= 0 && Doc.GetCharAt(c) == Closers[i])
                {
                    Doc.Remove(c - 1, 2);
                    e.Handled = true;
                    return;
                }
            }
        }

        e.Handled = (mods, key) switch
        {
            (ModifierKeys.Control, Key.OemQuestion) or (ModifierKeys.Control, Key.Divide) => Run(ToggleComment),
            (ModifierKeys.Control, Key.D) => Run(DuplicateSelectionOrLine),
            (ModifierKeys.Alt, Key.Up) => Run(() => MoveLines(-1)),
            (ModifierKeys.Alt, Key.Down) => Run(() => MoveLines(+1)),
            (ModifierKeys.Control | ModifierKeys.Shift, Key.K) => Run(DeleteLines),
            (ModifierKeys.Control, Key.Enter) => Run(() => InsertLine(below: true)),
            (ModifierKeys.Control | ModifierKeys.Shift, Key.Enter) => Run(() => InsertLine(below: false)),
            (ModifierKeys.Control, Key.L) => Run(SelectLine),
            (ModifierKeys.Control, Key.Space) => Run(TriggerCompletion),
            (ModifierKeys.Control, Key.OemCloseBrackets) => Run(() => IndentSelection(+1)),
            (ModifierKeys.Control, Key.OemOpenBrackets) => Run(() => IndentSelection(-1)),
            (ModifierKeys.Control, Key.B) when IsMarkdown => Run(() => WrapSelection("**", "**")),
            (ModifierKeys.Control, Key.I) when IsMarkdown => Run(() => WrapSelection("*", "*")),
            (ModifierKeys.Control | ModifierKeys.Shift, Key.X) when IsMarkdown => Run(() => WrapSelection("~~", "~~")),
            (ModifierKeys.Control, Key.K) when IsMarkdown => Run(InsertLink),
            (ModifierKeys.Control, Key.Oem3) when IsMarkdown => Run(() => WrapSelection("`", "`")),
            (ModifierKeys.Control, Key.T) when IsMarkdown => Run(ToggleTask),
            _ => false,
        };
    }

    private static bool Run(Action a) { a(); return true; }
    private static bool Run(Func<bool> f) => f() || true;

    // ================================================================== editing commands

    private (DocumentLine first, DocumentLine last) SelectedLines()
    {
        var sel = _editor.TextArea.Selection;
        if (sel.IsEmpty)
        {
            var l = Doc.GetLineByOffset(_editor.CaretOffset);
            return (l, l);
        }
        int start = _editor.SelectionStart, end = _editor.SelectionStart + _editor.SelectionLength;
        var first = Doc.GetLineByOffset(start);
        var last = Doc.GetLineByOffset(end);
        // A selection ending at column 0 doesn't include that line.
        if (last.Offset == end && last.LineNumber > first.LineNumber) last = last.PreviousLine;
        return (first, last);
    }

    public void ToggleComment()
    {
        var (first, last) = SelectedLines();
        using var _ = Doc.RunUpdate();

        if (_lang.LineComment is { } token)
        {
            var lines = Enumerable.Range(first.LineNumber, last.LineNumber - first.LineNumber + 1).Select(Doc.GetLineByNumber).ToList();
            var nonEmpty = lines.Where(l => LineText(l).Trim().Length > 0).ToList();
            if (nonEmpty.Count == 0) return;
            bool allCommented = nonEmpty.All(l => LineText(l).TrimStart().StartsWith(token));
            int minIndent = nonEmpty.Min(l => LeadingWhitespace(LineText(l)).Length);
            foreach (var l in Enumerable.Reverse(nonEmpty))
            {
                string t = LineText(l);
                if (allCommented)
                {
                    int idx = t.IndexOf(token, StringComparison.Ordinal);
                    int len = token.Length + (idx + token.Length < t.Length && t[idx + token.Length] == ' ' ? 1 : 0);
                    Doc.Remove(l.Offset + idx, len);
                }
                else Doc.Insert(l.Offset + minIndent, token + " ");
            }
            return;
        }

        if (_lang.BlockStart is { } bs && _lang.BlockEnd is { } be)
        {
            int start = first.Offset, end = last.EndOffset;
            string text = Doc.GetText(start, end - start);
            string trimmed = text.Trim();
            if (trimmed.StartsWith(bs) && trimmed.EndsWith(be))
            {
                int s = text.IndexOf(bs, StringComparison.Ordinal);
                int e = text.LastIndexOf(be, StringComparison.Ordinal);
                string inner = text[(s + bs.Length)..e];
                if (inner.StartsWith(' ')) inner = inner[1..];
                if (inner.EndsWith(' ')) inner = inner[..^1];
                Doc.Replace(start, end - start, text[..s] + inner + text[(e + be.Length)..]);
            }
            else
            {
                string indent = LeadingWhitespace(text);
                Doc.Replace(start, end - start, indent + bs + " " + text.TrimStart() + " " + be);
            }
        }
    }

    public void DuplicateSelectionOrLine()
    {
        if (_editor.SelectionLength > 0)
        {
            string sel = _editor.SelectedText;
            int end = _editor.SelectionStart + _editor.SelectionLength;
            Doc.Insert(end, sel);
            _editor.Select(end, sel.Length);
            return;
        }
        var line = Doc.GetLineByOffset(_editor.CaretOffset);
        int col = _editor.CaretOffset - line.Offset;
        string text = LineText(line);
        Doc.Insert(line.EndOffset, Environment.NewLine + text);
        _editor.CaretOffset = line.NextLine!.Offset + col;
    }

    public void MoveLines(int direction)
    {
        var (first, last) = SelectedLines();
        if (direction < 0 && first.PreviousLine is null) return;
        if (direction > 0 && last.NextLine is null) return;

        int selStart = _editor.SelectionStart, selLen = _editor.SelectionLength, caret = _editor.CaretOffset;
        string block = Doc.GetText(first.Offset, last.EndOffset - first.Offset);
        using var _ = Doc.RunUpdate();

        if (direction < 0)
        {
            var above = first.PreviousLine!;
            string aboveText = LineText(above);
            int shift = aboveText.Length + Environment.NewLine.Length;
            Doc.Replace(above.Offset, last.EndOffset - above.Offset, block + Environment.NewLine + aboveText);
            if (selLen > 0) _editor.Select(selStart - shift, selLen); else _editor.CaretOffset = caret - shift;
        }
        else
        {
            var below = last.NextLine!;
            string belowText = LineText(below);
            int shift = belowText.Length + Environment.NewLine.Length;
            Doc.Replace(first.Offset, below.EndOffset - first.Offset, belowText + Environment.NewLine + block);
            if (selLen > 0) _editor.Select(selStart + shift, selLen); else _editor.CaretOffset = caret + shift;
        }
    }

    public void DeleteLines()
    {
        var (first, last) = SelectedLines();
        int start = first.Offset;
        int end = last.NextLine?.Offset ?? last.EndOffset;
        if (last.NextLine is null && first.PreviousLine is not null) start = first.PreviousLine.EndOffset;
        Doc.Remove(start, end - start);
    }

    private void InsertLine(bool below)
    {
        var line = Doc.GetLineByOffset(_editor.CaretOffset);
        string indent = LeadingWhitespace(LineText(line));
        if (below)
        {
            Doc.Insert(line.EndOffset, Environment.NewLine + indent);
            _editor.CaretOffset = line.NextLine!.EndOffset;
        }
        else
        {
            Doc.Insert(line.Offset, indent + Environment.NewLine);
            _editor.CaretOffset = line.Offset + indent.Length;
        }
    }

    private void SelectLine()
    {
        var (first, last) = SelectedLines();
        int end = last.NextLine?.Offset ?? last.EndOffset;
        // Pressing Ctrl+L again extends to the next line.
        if (_editor.SelectionLength > 0 && _editor.SelectionStart == first.Offset && _editor.SelectionStart + _editor.SelectionLength == end && last.NextLine is not null)
            end = last.NextLine.NextLine?.Offset ?? last.NextLine.EndOffset;
        _editor.Select(first.Offset, end - first.Offset);
    }

    private bool IndentSelection(int direction)
    {
        var (first, last) = SelectedLines();
        using var _ = Doc.RunUpdate();
        for (int n = first.LineNumber; n <= last.LineNumber; n++)
        {
            var l = Doc.GetLineByNumber(n);
            if (direction > 0) Doc.Insert(l.Offset, IndentUnit);
            else
            {
                string ws = LeadingWhitespace(LineText(l));
                int remove = ws.StartsWith('\t') ? 1 : Math.Min(ws.Length, IndentUnit.Length);
                if (remove > 0) Doc.Remove(l.Offset, remove);
            }
        }
        return true;
    }

    public void WrapSelection(string prefix, string suffix)
    {
        int start = _editor.SelectionStart, len = _editor.SelectionLength;
        string sel = _editor.SelectedText;
        // Toggle off if already wrapped.
        if (start >= prefix.Length && start + len + suffix.Length <= Doc.TextLength
            && Doc.GetText(start - prefix.Length, prefix.Length) == prefix
            && Doc.GetText(start + len, suffix.Length) == suffix)
        {
            using var _ = Doc.RunUpdate();
            Doc.Remove(start + len, suffix.Length);
            Doc.Remove(start - prefix.Length, prefix.Length);
            _editor.Select(start - prefix.Length, len);
            return;
        }
        Doc.Replace(start, len, prefix + sel + suffix);
        _editor.Select(start + prefix.Length, len);
    }

    private void InsertLink()
    {
        string sel = _editor.SelectedText;
        int start = _editor.SelectionStart;
        bool looksLikeUrl = Uri.TryCreate(sel, UriKind.Absolute, out _);
        string text = looksLikeUrl ? $"[]({sel})" : $"[{sel}]()";
        Doc.Replace(start, sel.Length, text);
        _editor.CaretOffset = looksLikeUrl ? start + 1 : start + text.Length - 1;
    }

    /// <summary>Ctrl+T in markdown: plain line → task → done task → plain task again.</summary>
    private void ToggleTask()
    {
        var line = Doc.GetLineByOffset(_editor.CaretOffset);
        string t = LineText(line);
        string indent = LeadingWhitespace(t);
        string body = t.TrimStart();
        string newText;
        if (body.StartsWith("- [ ] ")) newText = indent + "- [x] " + body[6..];
        else if (body.StartsWith("- [x] ", StringComparison.OrdinalIgnoreCase)) newText = indent + "- [ ] " + body[6..];
        else if (body.StartsWith("- ") || body.StartsWith("* ")) newText = indent + "- [ ] " + body[2..];
        else newText = indent + "- [ ] " + body;
        int col = _editor.CaretOffset - line.Offset;
        Doc.Replace(line.Offset, line.Length, newText);
        _editor.CaretOffset = line.Offset + Math.Clamp(col + (newText.Length - t.Length), 0, newText.Length);
    }

    public void GoToLine(int lineNumber, int column = 1, int selectLength = 0)
    {
        lineNumber = Math.Clamp(lineNumber, 1, Doc.LineCount);
        var line = Doc.GetLineByNumber(lineNumber);
        int offset = line.Offset + Math.Clamp(column - 1, 0, line.Length);
        _editor.Select(offset, Math.Min(selectLength, Doc.TextLength - offset));
        _editor.CaretOffset = offset + Math.Min(selectLength, Doc.TextLength - offset);
        _editor.ScrollTo(lineNumber, column);
        _editor.TextArea.Caret.BringCaretToView();
        _editor.Focus();
    }

    /// <summary>
    /// Insert something that came from elsewhere (a video): after the selection rather than over it, spaced from the word
    /// before or on its own line, and without taking the focus.
    /// </summary>
    public void InsertQuietly(string text, bool ownLine)
    {
        int offset = _editor.SelectionLength > 0 ? _editor.SelectionStart + _editor.SelectionLength : _editor.CaretOffset;
        var line = Doc.GetLineByOffset(offset);
        string newline = line.DelimiterLength == 2 || line.DelimiterLength == 0 && Doc.Text.Contains("\r\n") ? "\r\n" : "\n";
        string insert;
        if (ownLine)
        {
            // Below the cursor's line, never through the middle of it; an empty line takes it as it is.
            bool empty = Doc.GetText(line.Offset, line.Length).Trim().Length == 0;
            offset = line.EndOffset;
            insert = (empty ? "" : newline) + text;
        }
        else
        {
            string before = Doc.GetText(line.Offset, offset - line.Offset);
            insert = (before.Length > 0 && !char.IsWhiteSpace(before[^1]) ? " " : "") + text + " ";
        }
        _editor.SelectionLength = 0;
        Doc.Insert(offset, insert);
        _editor.CaretOffset = offset + insert.Length;
        _editor.TextArea.Caret.BringCaretToView();
    }

    public void InsertAtCaret(string text)
    {
        int offset = _editor.SelectionLength > 0 ? _editor.SelectionStart : _editor.CaretOffset;
        Doc.Replace(offset, _editor.SelectionLength, text);
        _editor.CaretOffset = offset + text.Length;
        _editor.Focus();
    }
}
