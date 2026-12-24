using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BadVault.Editor;
using BadVault.Services;
using BadVault.Services.Sketch;
using BadVault.ViewModels;
using ICSharpCode.AvalonEdit.Folding;
using ICSharpCode.AvalonEdit.Search;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace BadVault.Views;

/// <summary>
/// One tab's content: the AvalonEdit editor and, for markdown, a live WebView2 preview.
/// Everything AvalonEdit-specific lives here or in /Editor, so view models stay plain.
/// </summary>
public partial class DocumentView : UserControl, IDocumentHost
{
    private DocumentViewModel? _vm;
    private EditorController? _controller;
    private FoldingManager? _folding;
    private Func<ICSharpCode.AvalonEdit.Document.ITextSource, IEnumerable<NewFolding>>? _foldingStrategy;
    private WebView2? _preview;
    private bool _previewReady;
    private bool _previewStale = true;
    private bool _syncingScroll;
    private readonly SearchPanel _search;
    private FocusDimmer? _dimmer;
    private bool _typewriter;
    private MainViewModel? _owner;

    public DocumentView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as DocumentViewModel);
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && _vm is not null)
            {
                UpdateLayoutForMode();
                Dispatcher.BeginInvoke(() => { if (_vm?.ShowsWrite == true) FocusWrite(); else if (_vm?.ShowsEditor == true) Editor.Focus(); }, System.Windows.Threading.DispatcherPriority.Input);
            }
        };

        _search = SearchPanel.Install(Editor);

        Editor.TextArea.TextView.BackgroundRenderers.Add(new BracketHighlighter(Editor));
        Editor.TextArea.TextView.BackgroundRenderers.Add(new OccurrenceHighlighter(Editor));
        Editor.TextArea.SelectionForeground = null;
        Editor.TextArea.SelectionBorder = null;
        Editor.TextArea.SelectionCornerRadius = 3;
        Editor.TextArea.TextView.CurrentLineBorder = null;
        ApplyThemeBrushes();
        Loaded += (_, _) => { ThemeService.Changed -= OnThemeChanged; ThemeService.Changed += OnThemeChanged; };
        Unloaded += (_, _) => ThemeService.Changed -= OnThemeChanged;

        Editor.TextArea.Caret.PositionChanged += (_, _) =>
        {
            if (_vm is null) return;
            _vm.CaretLine = Editor.TextArea.Caret.Line;
            _vm.CaretColumn = Editor.TextArea.Caret.Column;
            _dimmer?.Update();
            if (_typewriter) Dispatcher.BeginInvoke(CenterCaret, System.Windows.Threading.DispatcherPriority.Loaded);
        };
        Editor.TextChanged += (_, _) => _dimmer?.Update();
        Editor.SizeChanged += (_, e) => { if (e.WidthChanged && IsFocus) UpdateFocusColumn(); };
        Editor.TextArea.SelectionChanged += (_, _) => { if (_vm is not null) _vm.SelectionLength = Editor.SelectionLength; };
        Editor.TextArea.TextView.ScrollOffsetChanged += (_, _) => SyncPreviewScroll();
        Editor.PreviewMouseWheel += OnEditorWheel;
        Editor.TextArea.PreviewMouseLeftButtonDown += OnEditorClick;
        CommandManager.AddPreviewExecutedHandler(Editor.TextArea, OnPreviewCommand);
        PreviewKeyDown += OnPreviewKeyDown;
    }

    // ================================================================== theme

    /// <summary>Editor colours that AvalonEdit takes as plain properties rather than resources.</summary>
    private void ApplyThemeBrushes()
    {
        Editor.TextArea.SelectionBrush = ThemeService.Brush("Selection");
        Editor.TextArea.Caret.CaretBrush = ThemeService.Brush("Accent");
        Editor.TextArea.TextView.CurrentLineBackground = ThemeService.Brush("CurrentLine");
        Editor.TextArea.TextView.LinkTextForegroundBrush = ThemeService.Brush("Accent2");
        _search.MarkerBrush = ThemeService.Brush("SearchMatch");
        if (_preview is not null) _preview.DefaultBackgroundColor = PreviewBackground();
    }

    private void OnThemeChanged()
    {
        _dimmer?.ClearCache();
        ApplyThemeBrushes();
        ApplySettings();                 // re-fetches the regenerated syntax highlighting
        Editor.TextArea.TextView.Redraw();
        _previewStale = true;            // code blocks in the preview are coloured by the theme too
        if (_vm?.ShowsPreview == true) RenderPreview();
        ApplyWriteTheme();
    }

    private static System.Drawing.Color PreviewBackground()
    {
        var c = ThemeService.Current["Bg2"];
        return System.Drawing.Color.FromArgb(c.R, c.G, c.B);
    }

    // ================================================================== wiring

    private void Attach(DocumentViewModel? vm)
    {
        AttachWrite(_vm, vm);
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm.TextSettled -= OnTextSettled;
            _vm.Host = null;
        }
        if (_owner is not null)
        {
            _owner.PropertyChanged -= OnOwnerPropertyChanged;
            _owner.FocusOptionsChanged -= ApplySettings;
            _owner = null;
        }
        _vm = vm;
        if (vm is null) return;
        _owner = vm.Owner;
        _owner.PropertyChanged += OnOwnerPropertyChanged;
        _owner.FocusOptionsChanged += ApplySettings;

        Editor.Document = vm.Document;
        vm.Host = this;
        vm.PropertyChanged += OnVmPropertyChanged;
        vm.TextSettled += OnTextSettled;
        ApplySettings();
        UpdateLayoutForMode();
    }

    private void OnOwnerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.IsFocusMode)) return;
        ApplySettings();
        UpdateLayoutForMode();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DocumentViewModel.ViewMode)) UpdateLayoutForMode();
    }

    public void ApplySettings()
    {
        if (_vm is null) return;
        var s = _vm.Owner.Settings;
        var lang = _vm.Language;

        Editor.FontFamily = new FontFamily(s.EditorFontFamily);
        Editor.FontSize = s.EditorFontSize;
        Editor.ShowLineNumbers = s.ShowLineNumbers && !_vm.IsMarkdown;
        Editor.WordWrap = _vm.IsMarkdown ? s.MarkdownWordWrap : s.WordWrap;
        Editor.SyntaxHighlighting = LanguageService.GetHighlighting(lang);
        Editor.Padding = _vm.IsMarkdown ? new Thickness(24, 12, 12, 0) : new Thickness(6, 8, 0, 0);

        var o = Editor.Options;
        o.ConvertTabsToSpaces = s.InsertSpaces;
        o.IndentationSize = s.TabSize;
        o.HighlightCurrentLine = s.HighlightCurrentLine;
        o.ShowSpaces = s.ShowWhitespace;
        o.ShowTabs = s.ShowWhitespace;
        o.EnableRectangularSelection = true;   // Alt+drag
        o.AllowScrollBelowDocument = true;
        o.EnableHyperlinks = true;
        o.EnableEmailHyperlinks = false;
        o.RequireControlModifierForHyperlinkClick = true;
        o.CutCopyWholeLine = true;
        o.EnableTextDragDrop = true;
        o.InheritWordWrapIndentation = true;

        // Rebuild language-dependent helpers (language can change on rename).
        if (_controller is not null && _controller.Language != lang)
        {
            _controller.Detach();
            _controller = null;
        }
        _controller ??= new EditorController(Editor, lang, s,
            () => _vm.Owner.Vault.Notes.Select(n => n.Name).Distinct().OrderBy(n => n),
            () => _vm.Owner.Vault.GetTags().Select(t => t.Tag));

        _foldingStrategy = FoldingStrategies.For(lang.Id);
        if (_foldingStrategy is not null && _folding is null) _folding = FoldingManager.Install(Editor.TextArea);
        if (_foldingStrategy is null && _folding is not null) { FoldingManager.Uninstall(_folding); _folding = null; }
        UpdateFoldings();
        ApplyFocus();
        ApplyWriteTheme();
    }

    // ================================================================== focus mode

    private bool IsFocus => _vm?.Owner.IsFocusMode == true;

    /// <summary>
    /// Focus mode on this tab: no header, margins or scrollbar, a centred column, bigger text; for Markdown also the
    /// dimming and typewriter scrolling (if switched on). Called at the end of ApplySettings, so leaving Focus is just
    /// ApplySettings again.
    /// </summary>
    private void ApplyFocus()
    {
        if (_vm is null) return;
        var s = _vm.Owner.Settings;
        bool focus = IsFocus;
        DocHeader.Visibility = focus ? Visibility.Collapsed : Visibility.Visible;
        Editor.VerticalScrollBarVisibility = focus ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto;
        Editor.HorizontalScrollBarVisibility = focus ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto;
        foreach (var margin in Editor.TextArea.LeftMargins.OfType<UIElement>())
            margin.Visibility = focus ? Visibility.Collapsed : Visibility.Visible;
        if (focus)
        {
            Editor.ShowLineNumbers = false;
            Editor.FontSize = s.EditorFontSize + 2;
            if (_vm.IsMarkdown) Editor.WordWrap = true;
            Editor.Options.HighlightCurrentLine = false;
            UpdateFocusColumn();
        }

        bool dim = focus && s.FocusDim && _vm.IsMarkdown;
        if (dim && _dimmer is null)
        {
            _dimmer = new FocusDimmer(Editor);
            Editor.TextArea.TextView.LineTransformers.Add(_dimmer); // after the syntax colouriser, so it fades its colours
        }
        else if (!dim && _dimmer is not null)
        {
            Editor.TextArea.TextView.LineTransformers.Remove(_dimmer);
            _dimmer = null;
        }
        _dimmer?.Update(force: true);
        Editor.TextArea.TextView.Redraw();

        _typewriter = focus && s.FocusTypewriter && _vm.IsMarkdown;
        if (_typewriter) Dispatcher.BeginInvoke(CenterCaret, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Pads the editor so the text is a column about FocusColumnChars wide, centred.</summary>
    private void UpdateFocusColumn()
    {
        if (_vm is null || Editor.ActualWidth <= 0) return;
        var probe = new FormattedText("0000000000", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(Editor.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), Editor.FontSize, Brushes.Black,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        double column = probe.WidthIncludingTrailingWhitespace / 10 * Math.Clamp(_vm.Owner.Settings.FocusColumnChars, 40, 160);
        double side = Math.Max(24, (Editor.ActualWidth - column) / 2);
        Editor.Padding = new Thickness(side, 28, side, 0);
    }

    /// <summary>Typewriter scrolling: keep the line you're typing on in the middle of the screen.</summary>
    private void CenterCaret()
    {
        if (!_typewriter || !Editor.IsVisible) return;
        var view = Editor.TextArea.TextView;
        view.EnsureVisualLines();
        var caret = Editor.TextArea.Caret.CalculateCaretRectangle();
        if (caret.IsEmpty) return;
        double target = caret.Top + caret.Height / 2 - view.ActualHeight / 2;
        if (Math.Abs(view.VerticalOffset - target) > 1) Editor.ScrollToVerticalOffset(Math.Max(0, target));
    }

    private void UpdateFoldings()
    {
        if (_folding is null || _foldingStrategy is null) return;
        try
        {
            _folding.UpdateFoldings(_foldingStrategy(Editor.Document), -1);
        }
        catch
        {
            // A folding bug must never take the editor down.
        }
    }

    private void OnTextSettled()
    {
        UpdateFoldings();
        _previewStale = true;
        if (_vm?.ShowsPreview == true && IsVisible) RenderPreview();
    }

    // ================================================================== layout modes

    private void UpdateLayoutForMode()
    {
        if (_vm is null) return;
        // Focus mode is for writing: Write stays Write (the page has its own Focus layout), anything
        // else shows the editor alone. The tab's view mode is left as it was.
        bool editor = _vm.ShowsEditor || IsFocus, preview = _vm.ShowsPreview && !IsFocus;
        UpdateWriteLayout(_vm.ShowsWrite);

        EditorColumn.Width = editor ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        PreviewColumn.Width = preview ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Splitter.Visibility = editor && preview ? Visibility.Visible : Visibility.Collapsed;
        Editor.Visibility = editor ? Visibility.Visible : Visibility.Collapsed;
        PreviewHost.Visibility = preview ? Visibility.Visible : Visibility.Collapsed;

        if (preview && IsVisible) // hidden tabs create their preview when first shown
        {
            EnsurePreview();
            if (_previewStale) RenderPreview();
        }
    }

    // ================================================================== preview

    private static Task<CoreWebView2Environment>? _environment;

    private static Task<CoreWebView2Environment> SharedEnvironment() =>
        _environment ??= CoreWebView2Environment.CreateAsync(null, Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BadVault", "WebView2"));

    private async void EnsurePreview()
    {
        if (_preview is not null || _vm is null) return;
        _preview = new WebView2
        {
            DefaultBackgroundColor = PreviewBackground(),
            AllowExternalDrop = false, // dropping a file on the preview must not navigate away from it
        };
        PreviewHost.Children.Add(_preview);
        try
        {
            await _preview.EnsureCoreWebView2Async(await SharedEnvironment());
            var core = _preview.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = true;
            // Let Ctrl+P, Ctrl+F, Ctrl+E... reach BadVault instead of the browser (Ctrl+P would print!).
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsZoomControlEnabled = true;
            if (_vm.Owner.Vault.RootPath is { } root)
                core.SetVirtualHostNameToFolderMapping(MarkdownRenderer.VaultHost, root, CoreWebView2HostResourceAccessKind.Allow);
            core.WebMessageReceived += OnPreviewMessage;
            core.NavigationCompleted += (_, _) => { _previewReady = true; RenderPreview(); };
            // After the shell page has loaded, the preview never navigates; links are handled in OnPreviewMessage.
            core.NavigationStarting += (_, e) =>
            {
                if (!_previewReady) return;
                e.Cancel = true;
                if (e.Uri.StartsWith("http")) MainViewModel.ShellOpen(e.Uri);
            };
            core.NewWindowRequested += (_, e) => { e.Handled = true; MainViewModel.ShellOpen(e.Uri); };
            core.NavigateToString(MarkdownRenderer.Shell);
        }
        catch (Exception ex)
        {
            PreviewHost.Children.Remove(_preview);
            _preview = null;
            PreviewFallback.Visibility = Visibility.Visible;
            PreviewFallback.Text = "The live preview needs the Microsoft Edge WebView2 Runtime.\n" +
                                   "It ships with Windows 11; on Windows 10 install it from Microsoft.\n\n" + ex.Message;
        }
    }

    private async void RenderPreview()
    {
        if (_vm is null || _preview?.CoreWebView2 is null || !_previewReady) return;
        _previewStale = false;
        string html;
        try
        {
            html = _vm.Owner.Renderer.Render(_vm.Document.Text, _vm.FilePath);
        }
        catch (Exception ex)
        {
            html = $"<pre>Render error: {System.Net.WebUtility.HtmlEncode(ex.Message)}</pre>";
        }
        string baseHref = _vm.Owner.Renderer.BaseHref(_vm.FilePath);
        var theme = ThemeService.Current;
        string script = $"setTheme({ThemeService.PreviewVariablesJson(theme)}, {(theme.IsDark ? "true" : "false")}); setContent({JsonSerializer.Serialize(html)}, {JsonSerializer.Serialize(baseHref)}, {_vm.Owner.Settings.PreviewFontSize.ToString(System.Globalization.CultureInfo.InvariantCulture)})";
        try { await _preview.CoreWebView2.ExecuteScriptAsync(script); } catch { /* view closing */ }
    }

    private async void SyncPreviewScroll()
    {
        if (_syncingScroll || _vm?.ViewMode != ViewMode.Split || _preview?.CoreWebView2 is null || !_previewReady) return;
        var tv = Editor.TextArea.TextView;
        double max = tv.DocumentHeight - tv.ActualHeight;
        double ratio = max <= 0 ? 0 : Math.Clamp(tv.VerticalOffset / max, 0, 1);
        _syncingScroll = true;
        try { await _preview.CoreWebView2.ExecuteScriptAsync($"scrollToRatio({ratio.ToString(System.Globalization.CultureInfo.InvariantCulture)})"); }
        catch { }
        finally { _syncingScroll = false; }
    }

    private void OnPreviewMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (_vm is null) return;
        using var json = JsonDocument.Parse(e.WebMessageAsJson);
        var root = json.RootElement;
        switch (root.GetProperty("type").GetString())
        {
            case "link":
                HandleLink(root.GetProperty("href").GetString() ?? "");
                break;
            case "task":
                ToggleTask(root.GetProperty("index").GetInt32());
                break;
            case "picture":
                if (VaultFile(root.GetProperty("src").GetString() ?? "") is { } picture)
                    DrawOnPicture(picture, link => SketchViewModel.IsSame(FileOf(link), picture), root.GetProperty("nth").GetInt32());
                break;
            case "jump":
                JumpToText(root.GetProperty("text").GetString() ?? "");
                break;
        }
    }

    // ------------------------------------------------------------------ drawing on the note's pictures

    /// <summary>A file in the vault from the address the pages know it by, or null.</summary>
    private string? VaultFile(string url)
    {
        if (_vm?.Owner.Vault.RootPath is not { } root || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Host != MarkdownRenderer.VaultHost) return null;
        return Path.GetFullPath(Path.Combine(root, Uri.UnescapeDataString(uri.AbsolutePath).TrimStart('/')));
    }

    private string? FileOf(PictureLink link) => link.IsWiki ? _vm!.Owner.Vault.ResolveLink(link.Target)
        : Uri.TryCreate(new Uri(_vm!.Owner.Renderer.BaseHref(_vm.FilePath)), link.Target, out var uri) ? VaultFile(uri.AbsoluteUri) : null;

    /// <summary>
    /// Double-click on a picture: into the Sketchpad. The <paramref name="nth"/> of the links that show it is the one that
    /// gets the copy; an anchor keeps its place while the note is written in meanwhile.
    /// </summary>
    private void DrawOnPicture(string? file, Func<PictureLink, bool> shows, int nth)
    {
        var vm = _vm!;
        var links = PictureLinks.Find(vm.Document.Text).Where(shows).ToList();
        PictureLink? clicked = nth >= 0 && nth < links.Count ? links[nth] : links.Count > 0 ? links[0] : null;
        file ??= clicked is { } c ? FileOf(c) : null;
        if (file is null || !File.Exists(file)) { vm.Owner.ShowToast("That picture isn't in the vault"); return; }
        if (clicked is not { } link) { SketchWindow.OpenFile(vm.Owner, file); return; }

        var place = vm.Document.CreateAnchor(link.Offset);
        SketchWindow.OpenFile(vm.Owner, file, async copy =>
        {
            if (!vm.Owner.Documents.Contains(vm)) return false; // the note was closed
            if (ReferenceEquals(_vm, vm) && vm.ShowsWrite) await FlushWriteAsync();
            var doc = vm.Document;
            if (place.IsDeleted || place.Offset + link.Target.Length > doc.TextLength || doc.GetText(place.Offset, link.Target.Length) != link.Target) return false;
            doc.Replace(place.Offset, link.Target.Length, link.WithName(copy));
            return true;
        });
    }

    internal void HandleLink(string href)
    {
        var owner = _vm!.Owner;
        if (href.StartsWith(MarkdownRenderer.NoteLinkPrefix))
        {
            string rest = href[MarkdownRenderer.NoteLinkPrefix.Length..];
            int hash = rest.IndexOf('#');
            string target = Uri.UnescapeDataString(hash >= 0 ? rest[..hash] : rest);
            string? heading = hash >= 0 ? Uri.UnescapeDataString(rest[(hash + 1)..]) : null;
            owner.OpenNoteLink(target, heading);
        }
        else if (href.StartsWith(MarkdownRenderer.TagLinkPrefix))
        {
            owner.OpenTag(Uri.UnescapeDataString(href[MarkdownRenderer.TagLinkPrefix.Length..]));
        }
        else if (href.StartsWith($"https://{MarkdownRenderer.VaultHost}/") && owner.Vault.RootPath is { } root)
        {
            // A relative markdown link to another file in the vault: [text](other.md)
            // Cut at "#" before unescaping: "C%23 intro.mp4" is a file with a # in its name.
            string[] parts = href[$"https://{MarkdownRenderer.VaultHost}/".Length..].Split('#', 2);
            string rel = Uri.UnescapeDataString(parts[0]);
            string full = Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (Services.Video.VideoFormats.IsVideo(full)) owner.OpenVideoAt(full, parts.Length > 1 ? Services.Video.TimeLink.Seconds(Uri.UnescapeDataString(parts[1])) : null);
            else if (File.Exists(full)) owner.OpenFile(full);
            else if (File.Exists(full + ".md")) owner.OpenFile(full + ".md");
            else owner.ShowToast($"Not found: {rel}");
        }
        else if (href.StartsWith("file:", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(href, UriKind.Absolute, out var uri))
        {
            // Videos outside the vault. Nothing else: a note from someone else shouldn't start a program with one click.
            if (Services.Video.VideoFormats.IsVideo(uri.LocalPath))
                owner.OpenVideoAt(uri.LocalPath, Services.Video.TimeLink.Seconds(Uri.UnescapeDataString(uri.Fragment)));
            else owner.ShowToast("Links to files outside the vault only open videos");
        }
        else if (href.StartsWith("http://") || href.StartsWith("https://") || href.StartsWith("mailto:"))
        {
            MainViewModel.ShellOpen(href);
        }
    }

    private void ToggleTask(int index)
    {
        int offset = MarkdownRenderer.FindTaskMarkerOffset(_vm!.Document.Text, index);
        if (offset < 0) return;
        char c = _vm.Document.GetCharAt(offset);
        _vm.Document.Replace(offset, 1, c == ' ' ? "x" : " ");
        RenderPreview();
    }

    /// <summary>Double-click in the preview: find that text in the source and put the caret there.</summary>
    private void JumpToText(string text)
    {
        if (_vm is null || text.Length < 3) return;
        string probe = text.Split('\n')[0].Trim();
        if (probe.Length > 30) probe = probe[..30];
        int idx = _vm.Document.Text.IndexOf(probe, StringComparison.Ordinal);
        if (idx < 0) return;
        if (_vm.ViewMode == ViewMode.Preview) _vm.ViewMode = ViewMode.Split;
        var loc = _vm.Document.GetLocation(idx);
        GoTo(loc.Line, loc.Column);
    }

    public async void ScrollPreviewToHeading(string heading)
    {
        if (_preview?.CoreWebView2 is null) return;
        string id = Regex.Replace(heading.ToLowerInvariant(), @"[^\w\- ]", "").Replace(' ', '-');
        try { await _preview.CoreWebView2.ExecuteScriptAsync($"scrollToHeading({JsonSerializer.Serialize(id)})"); } catch { }
    }

    // ================================================================== editor input extras

    private void OnEditorWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control || _vm is null) return;
        var s = _vm.Owner.Settings;
        s.EditorFontSize = Math.Clamp(s.EditorFontSize + (e.Delta > 0 ? 1 : -1), 8, 40);
        foreach (var d in _vm.Owner.Documents) d.Host?.ApplySettings();
        e.Handled = true;
    }

    /// <summary>Ctrl+click on a [[wiki link]], a [link](target) or #tag in the editor follows it.</summary>
    private void OnEditorClick(object sender, MouseButtonEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control || _vm is not { IsMarkdown: true }) return;
        var pos = Editor.GetPositionFromPoint(e.GetPosition(Editor));
        if (pos is null) return;
        var line = Editor.Document.GetLineByNumber(pos.Value.Line);
        string text = Editor.Document.GetText(line.Offset, line.Length);
        int col = pos.Value.Column - 1;

        foreach (Match m in VaultService.WikiLinkRegex().Matches(text))
            if (col >= m.Index && col <= m.Index + m.Length)
            {
                _vm.Owner.OpenNoteLink(m.Groups["target"].Value.Trim(), m.Groups["heading"].Success ? m.Groups["heading"].Value.TrimStart('#') : null);
                e.Handled = true;
                return;
            }
        foreach (Match m in VaultService.MarkdownLinkRegex().Matches(text))
            if (col >= m.Index && col <= m.Index + m.Length)
            {
                FollowMarkdownLink(m.Groups["target"].Value);
                e.Handled = true;
                return;
            }
        foreach (Match m in VaultService.TagRegex().Matches(text))
            if (col >= m.Index && col <= m.Index + m.Length)
            {
                _vm.Owner.OpenTag(m.Groups["tag"].Value);
                e.Handled = true;
                return;
            }
    }

    /// <summary>A link as written in the note: "talk.mp4#t=754", "https://…", "#heading".</summary>
    internal void FollowMarkdownLink(string target)
    {
        if (target.StartsWith('#')) { ScrollPreviewToHeading(Uri.UnescapeDataString(target[1..]).Replace('-', ' ')); return; }
        if (Uri.TryCreate(new Uri(_vm!.Owner.Renderer.BaseHref(_vm.FilePath)), target, out var uri)) HandleLink(uri.AbsoluteUri);
    }

    /// <summary>Paste an image from the clipboard into a note: saved to the attachments folder and linked.</summary>
    private void OnPreviewCommand(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Paste) return;
        if (SavePastedImage() is not { } link) return;
        InsertText(link);
        e.Handled = true;
    }

    /// <summary>If the clipboard holds an image and this is a note in a vault, save it and return the ![[link]] to insert.</summary>
    private string? SavePastedImage()
    {
        if (_vm is not { IsMarkdown: true } || !Clipboard.ContainsImage() || _vm.Owner.Vault.RootPath is not { } root) return null;
        try
        {
            var image = Clipboard.GetImage();
            if (image is null) return null;
            string folder = Path.Combine(root, _vm.Owner.Settings.AttachmentsFolder);
            Directory.CreateDirectory(folder);
            string name = $"Pasted image {DateTime.Now:yyyyMMdd-HHmmss}.png";
            using (var fs = File.Create(Path.Combine(folder, name)))
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                encoder.Save(fs);
            }
            _vm.Owner.ShowToast($"🖼 Saved {name}");
            return $"![[{name}]]";
        }
        catch (Exception ex)
        {
            _vm.Owner.ShowToast($"⚠ Couldn't paste image: {ex.Message}");
            return null;
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (HandleWriteKey(e)) { e.Handled = true; return; }
        // Esc in reading view goes back to editing.
        if (e.Key == Key.Escape && _vm?.ViewMode == ViewMode.Preview && !IsFocus) { _vm.ViewMode = ViewMode.Split; e.Handled = true; }
    }

    // ================================================================== IDocumentHost

    public void GoTo(int line, int column = 1, int selectLength = 0)
    {
        // Write mode: jump to a heading in place (an outline click); anything else needs the source.
        if (_vm is { ShowsWrite: true } && _vm.Outline.FirstOrDefault(o => o.Line == line) is { } heading)
        {
            WriteScrollToHeading(heading.Title);
            return;
        }
        if (_vm is { ShowsEditor: false }) _vm.ViewMode = ViewMode.Split;
        _controller?.GoToLine(line, column, selectLength);
        if (_vm?.IsMarkdown == true && _vm.ShowsPreview)
        {
            var item = _vm.Outline.FirstOrDefault(o => o.Line == line);
            if (item is not null) ScrollPreviewToHeading(item.Title);
        }
    }

    public void InsertText(string text)
    {
        if (_vm is { ShowsWrite: true }) { WriteInsertText(text); return; }
        if (_vm is { ShowsEditor: false }) _vm.ViewMode = ViewMode.Split;
        _controller?.InsertAtCaret(text);
    }

    public void InsertTimeLink(string text, string href)
    {
        if (_vm is { ShowsWrite: true }) { RunWriteScript($"bv.insertLink({JsonSerializer.Serialize(href)}, {JsonSerializer.Serialize(text)})"); return; }
        if (_vm is { ShowsEditor: false }) _vm.ViewMode = ViewMode.Split;
        _controller?.InsertQuietly($"[{text}]({href})", ownLine: false);
    }

    public void RefreshPictures()
    {
        if (_vm?.ShowsPreview == true) RenderPreview();
        else _previewStale = true;
    }

    public void InsertPicture(string markdown)
    {
        if (_vm is { ShowsWrite: true }) { WriteInsertText(markdown); return; }
        if (_vm is { ShowsEditor: false }) _vm.ViewMode = ViewMode.Split;
        _controller?.InsertQuietly(markdown, ownLine: true);
    }

    public void FocusEditor()
    {
        if (_vm is { ShowsWrite: true }) FocusWrite();
        else Editor.Focus();
    }

    public void ShowFind()
    {
        if (_vm is { ShowsWrite: true }) { WriteFind(replace: false); return; }
        if (_vm is { ShowsEditor: false }) _vm.ViewMode = ViewMode.Split;
        _search.Open();
    }

    public void ShowFindReplace()
    {
        if (_vm is { ShowsWrite: true }) { WriteFind(replace: true); return; }   // the page's own find bar
        FindReplaceWindow.ShowFor(Editor, Window.GetWindow(this)!);
    }

    // ================================================================== context menu

    private void OnToggleComment(object sender, RoutedEventArgs e) => _controller?.ToggleComment();
    private void OnDuplicate(object sender, RoutedEventArgs e) => _controller?.DuplicateSelectionOrLine();
    private void OnFindReplace(object sender, RoutedEventArgs e) => ShowFindReplace();
    private void OnSearchVault(object sender, RoutedEventArgs e) => _vm?.Owner.SearchInVaultCommand.Execute(Editor.SelectedText);

    /// <summary>Narrow header: drop "195 words · 1 min read" (still a markdown doc, so the binding brings it back).</summary>
    private void OnHeaderSizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool narrow = e.NewSize.Width < 520;
        DocStats.MaxWidth = narrow ? 0 : double.PositiveInfinity;
        DocStats.Margin = narrow ? new Thickness(0) : new Thickness(0, 0, 12, 0);
    }
}
