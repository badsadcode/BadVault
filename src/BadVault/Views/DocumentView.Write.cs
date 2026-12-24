using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using BadVault.Services;
using BadVault.ViewModels;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace BadVault.Views;

/// <summary>
/// Write mode: WYSIWYG editing with Milkdown (web/write) in a second WebView2.
///
/// The TextDocument stays the one source of truth. The page gets the whole note on load and
/// sends the whole note back (debounced) after edits; we apply only the changed span to the
/// TextDocument, so AvalonEdit's undo, dirty tracking, autosave and drafts all just work.
/// Milkdown's preserve-source mode means untouched blocks come back byte-for-byte.
/// </summary>
public partial class DocumentView
{
    private const string WriteOrigin = "https://write.badvault/";

    private WebView2? _write;
    private bool _writeReady;          // the page has said "ready"
    private bool _writeStale = true;   // the TextDocument changed since the page last saw it
    private bool _writeReloadQueued;
    private bool _applyingWrite;       // we're the ones changing the TextDocument

    /// <summary>True once the page has loaded the note (for the smoke test).</summary>
    internal bool IsWriteReady => _writeReady && !_writeStale;

    private void AttachWrite(DocumentViewModel? old, DocumentViewModel? vm)
    {
        if (old is not null) old.Document.TextChanged -= OnDocumentTextChangedForWrite;
        if (vm is not null) vm.Document.TextChanged += OnDocumentTextChangedForWrite;
        _writeStale = true;
    }

    private void OnDocumentTextChangedForWrite(object? sender, EventArgs e)
    {
        if (_applyingWrite) return;
        _writeStale = true;
        if (_vm?.ShowsWrite != true || !IsVisible || _writeReloadQueued) return;
        // Coalesce: a find-and-replace or file reload fires many changes.
        _writeReloadQueued = true;
        Dispatcher.BeginInvoke(() => { _writeReloadQueued = false; if (_writeStale) LoadWrite(); },
            System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>Called from UpdateLayoutForMode.</summary>
    private void UpdateWriteLayout(bool write)
    {
        WriteHost.Visibility = write ? Visibility.Visible : Visibility.Collapsed;
        Panes.Visibility = write ? Visibility.Collapsed : Visibility.Visible;
        if (write && IsVisible)
        {
            EnsureWrite();
            if (_writeStale) LoadWrite();
            Dispatcher.BeginInvoke(FocusWrite, System.Windows.Threading.DispatcherPriority.Input);
        }
        else if (!write && _writeReady)
        {
            _ = FlushWriteAsync(); // leaving Write: hand over anything still being debounced
        }
    }

    private async void EnsureWrite()
    {
        if (_write is not null || _vm is null) return;
        _write = new WebView2
        {
            DefaultBackgroundColor = PreviewBackground(),
            AllowExternalDrop = false,
        };
        WriteHost.Children.Add(_write);
        try
        {
            await _write.EnsureCoreWebView2Async(await SharedEnvironment());
            var core = _write.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = true;   // spellcheck suggestions live there
            core.Settings.AreBrowserAcceleratorKeysEnabled = false; // Ctrl+P, Ctrl+F... are BadVault's; editing keys still work
            core.Settings.IsZoomControlEnabled = false;
            if (_vm.Owner.Vault.RootPath is { } root)
                core.SetVirtualHostNameToFolderMapping(MarkdownRenderer.VaultHost, root, CoreWebView2HostResourceAccessKind.Allow);
            core.AddWebResourceRequestedFilter(WriteOrigin + "*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += OnWriteResource;
            core.WebMessageReceived += OnWriteMessage;
            core.NavigationStarting += (_, e) =>
            {
                if (e.Uri.StartsWith(WriteOrigin)) return;
                e.Cancel = true; // the page never navigates; links go through OnWriteMessage
            };
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.Navigate(WriteOrigin + "write.html");
        }
        catch (Exception ex)
        {
            WriteHost.Children.Remove(_write);
            _write = null;
            WriteFallback.Visibility = Visibility.Visible;
            WriteFallback.Text = "Write mode needs the Microsoft Edge WebView2 Runtime.\n" +
                                 "It ships with Windows 11; on Windows 10 install it from Microsoft.\n\n" + ex.Message;
        }
    }

    /// <summary>Serves write.html and the bundle from embedded resources.</summary>
    private void OnWriteResource(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (_write?.CoreWebView2 is not { } core) return;
        string name = new Uri(e.Request.Uri).AbsolutePath.TrimStart('/');
        string? type = Path.GetExtension(name) switch
        {
            ".html" => "text/html",
            ".js" => "text/javascript",
            ".css" => "text/css",
            _ => null,
        };
        var stream = type is null ? null : Assembly.GetExecutingAssembly().GetManifestResourceStream("BadVault.Assets." + name);
        e.Response = stream is null
            ? core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "")
            : core.Environment.CreateWebResourceResponse(stream, 200, "OK", $"Content-Type: {type}; charset=utf-8");
    }

    private string WriteThemeScript()
    {
        var theme = ThemeService.Current;
        var settings = _vm!.Owner.Settings;
        return $"bv.setTheme({ThemeService.PreviewVariablesJson(theme)}, {(theme.IsDark ? "true" : "false")}, " +
               $"{settings.PreviewFontSize.ToString(System.Globalization.CultureInfo.InvariantCulture)});" +
               $"bv.setToolbar({(settings.WriteToolbar ? "true" : "false")});" +
               WriteFocusScript();
    }

    /// <summary>Focus mode in the page: column, dimming and typewriter scrolling, from the same settings as the editor.</summary>
    private string WriteFocusScript()
    {
        var s = _vm!.Owner.Settings;
        var options = new { on = IsFocus, dim = s.FocusDim, typewriter = s.FocusTypewriter, columnChars = s.FocusColumnChars };
        return $"bv.setFocus({JsonSerializer.Serialize(options)});";
    }

    /// <summary>Theme, font size and toolbar setting (after a theme switch or Settings → OK).</summary>
    private async void ApplyWriteTheme()
    {
        if (_write is not null) _write.DefaultBackgroundColor = PreviewBackground();
        if (!_writeReady || _write?.CoreWebView2 is null || _vm is null) return;
        try { await _write.CoreWebView2.ExecuteScriptAsync(WriteThemeScript()); } catch { /* closing */ }
    }

    /// <summary>(Re)load the note into the page. Resets Write mode's own undo history.</summary>
    private async void LoadWrite()
    {
        if (!_writeReady || _write?.CoreWebView2 is null || _vm is null) return;
        _writeStale = false;
        string text = _vm.Document.Text;
        string baseHref = _vm.Owner.Renderer.BaseHref(_vm.FilePath);
        string script = WriteThemeScript() + $"bv.load({JsonSerializer.Serialize(text)}, {JsonSerializer.Serialize(baseHref)});" + WriteVaultScript();
        try { await _write.CoreWebView2.ExecuteScriptAsync(script); } catch { }
    }

    /// <summary>Note names and tags for [[ / # completion and for dimming links to missing notes.</summary>
    private string WriteVaultScript()
    {
        var vault = _vm!.Owner.Vault;
        var notes = vault.Notes.Select(n => n.Name).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n).ToList();
        var tags = vault.GetTags().Select(t => t.Tag).Distinct().ToList();
        return $"bv.setVault({JsonSerializer.Serialize(new { notes, tags })});";
    }

    /// <summary>Make the page send any edit it is still debouncing, and wait until it's in the TextDocument.</summary>
    internal async Task FlushWriteAsync()
    {
        if (!_writeReady || _write?.CoreWebView2 is null) return;
        try
        {
            string json = await _write.CoreWebView2.ExecuteScriptAsync("bv.flush()");
            if (JsonSerializer.Deserialize<string?>(json) is { } markdown) ApplyWriteChange(markdown);
        }
        catch { }
    }

    private void OnWriteMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (_vm is null) return;
        using var json = JsonDocument.Parse(e.WebMessageAsJson);
        var root = json.RootElement;
        switch (root.GetProperty("type").GetString())
        {
            case "ready":
                _writeReady = true;
                LoadWrite();
                if (_vm.ShowsWrite && IsVisible) FocusWrite();
                break;
            case "change":
                ApplyWriteChange(root.GetProperty("markdown").GetString() ?? "");
                break;
            case "link":
                OpenWriteLink(root.GetProperty("kind").GetString() ?? "", root.GetProperty("target").GetString() ?? "");
                break;
            case "picture": // double-click on a ![[picture.png]] chip, or on a picture itself
                string target = root.GetProperty("target").GetString() ?? "";
                bool wiki = root.GetProperty("wiki").GetBoolean();
                DrawOnPicture(null, link => link.IsWiki == wiki && Uri.UnescapeDataString(link.Target.Trim()) == Uri.UnescapeDataString(target), root.GetProperty("nth").GetInt32());
                break;
            case "pickImage":
                PickWriteImage();
                break;
            case "sketch":
                _vm.Owner.InsertSketchCommand.Execute(null);
                break;
        }
    }

    /// <summary>Toolbar "Insert image": pick a picture, bring it into the vault, insert it at the caret.</summary>
    private void PickWriteImage()
    {
        if (_vm is null) return;
        var owner = _vm.Owner;
        if (owner.Vault.RootPath is not { } vault)
        {
            owner.ShowToast("⚠ Open a vault first: images are stored inside it");
            return;
        }
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Insert image",
            Filter = "Images|" + string.Join(";", ImageImport.Extensions.Select(e => "*" + e)) + "|All files|*.*",
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            try
            {
                var (src, file, copied) = ImageImport.Import(vault, owner.Settings.AttachmentsFolder, _vm.FilePath, dialog.FileName);
                if (copied) owner.ShowToast($"🖼 Copied {Path.GetFileName(file)} into {owner.Settings.AttachmentsFolder}");
                string alt = Path.GetFileNameWithoutExtension(file);
                RunWriteScript($"bv.insertImage({JsonSerializer.Serialize(src)}, {JsonSerializer.Serialize(alt)})");
            }
            catch (Exception ex)
            {
                owner.ShowToast($"⚠ Couldn't insert image: {ex.Message}");
            }
        }
        FocusWrite();
    }

    /// <summary>Apply the page's version of the note as one minimal replacement (one undo step in Edit mode).</summary>
    private void ApplyWriteChange(string markdown)
    {
        if (_vm is null) return;
        var doc = _vm.Document;
        var patch = TextPatch.Between(doc.Text, markdown);
        if (patch.IsEmpty) return;
        _applyingWrite = true;
        try { doc.Replace(patch.Offset, patch.RemoveLength, patch.Insert); }
        finally { _applyingWrite = false; }
    }

    private void OpenWriteLink(string kind, string target)
    {
        var owner = _vm!.Owner;
        switch (kind)
        {
            case "wiki":
                int hash = target.IndexOf('#');
                owner.OpenNoteLink(hash >= 0 ? target[..hash] : target, hash >= 0 ? target[(hash + 1)..] : null);
                break;
            case "tag":
                owner.OpenTag(target);
                break;
            case "url":
                FollowMarkdownLink(target);
                break;
        }
    }

    private async void FocusWrite()
    {
        if (_write is null || _vm?.ShowsWrite != true) return;
        _write.Focus();
        // Notes may have been created since the page loaded: refresh the completion lists too.
        if (_writeReady && _write.CoreWebView2 is not null)
            try { await _write.CoreWebView2.ExecuteScriptAsync(WriteVaultScript() + "bv.focus()"); } catch { }
    }

    private async void RunWriteScript(string script)
    {
        if (!_writeReady || _write?.CoreWebView2 is null) return;
        try { await _write.CoreWebView2.ExecuteScriptAsync(script); } catch { }
    }

    /// <summary>Run script in the Write page and return its JSON result (smoke test).</summary>
    internal async Task<string?> WriteEvalAsync(string script)
    {
        if (!_writeReady || _write?.CoreWebView2 is null) return null;
        try { return await _write.CoreWebView2.ExecuteScriptAsync(script); } catch { return null; }
    }

    /// <summary>The same for the preview.</summary>
    internal async Task<string?> PreviewEvalAsync(string script)
    {
        if (_preview?.CoreWebView2 is null) return null;
        try { return await _preview.CoreWebView2.ExecuteScriptAsync(script); } catch { return null; }
    }

    /// <summary>Open the page's find bar (Ctrl+F; Ctrl+H / Find and Replace with the replace row).</summary>
    internal void WriteFind(bool replace)
    {
        _write?.Focus();
        RunWriteScript($"bv.find({(replace ? "true" : "false")})");
    }

    /// <summary>
    /// Esc in Focus mode: the page gets the first say (it closes the find bar, the / menu, the link box),
    /// and only an Esc it didn't use leaves Focus.
    /// </summary>
    internal async Task WriteEscapeInFocusAsync()
    {
        string? used = await WriteEvalAsync("bv.escape()");
        if (used != "true" && _vm is not null) _vm.Owner.IsFocusMode = false;
    }

    internal void WriteCommand(string name) => RunWriteScript($"bv.command({JsonSerializer.Serialize(name)})");
    private void WriteInsertText(string text) => RunWriteScript($"bv.insertText({JsonSerializer.Serialize(text)})");
    private void WriteScrollToHeading(string text) => RunWriteScript($"bv.scrollToHeading({JsonSerializer.Serialize(text)})");

    /// <summary>
    /// Keys while typing in Write mode. WPF sees them before the page does, so the window's own
    /// shortcuts would win (Ctrl+B is "toggle sidebar"): formatting keys go to the page instead,
    /// and every other app shortcut first makes the page hand over its pending edit.
    /// </summary>
    private bool HandleWriteKey(KeyEventArgs e)
    {
        if (_vm?.ShowsWrite != true || _write?.IsKeyboardFocusWithin != true) return false;
        var mods = Keyboard.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (mods == ModifierKeys.Control)
        {
            string? command = key switch
            {
                Key.B => "bold",
                Key.I => "italic",
                Key.D1 => "h1", Key.D2 => "h2", Key.D3 => "h3", Key.D0 => "paragraph",
                _ => null,
            };
            if (command is not null) { WriteCommand(command); return true; }
            if (key is Key.F or Key.H) { WriteFind(replace: key == Key.H); return true; }
            if (key == Key.V && SavePastedImage() is { } link) { WriteInsertText(link); return true; }
        }
        if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.X) { WriteCommand("strike"); return true; }        if (mods == ModifierKeys.Control && key == Key.OemTilde) { WriteCommand("code"); return true; }

        // Plain typing and editing keys belong to the page.
        bool editingKey = mods == ModifierKeys.Control && key is Key.A or Key.C or Key.V or Key.X or Key.Z or Key.Y
                                                            or Key.Left or Key.Right or Key.Up or Key.Down
                                                            or Key.Home or Key.End or Key.Back or Key.Delete;
        if (mods == ModifierKeys.None || mods == ModifierKeys.Shift || editingKey
            || mods == (ModifierKeys.Control | ModifierKeys.Shift) && key is Key.Z or Key.Left or Key.Right or Key.Home or Key.End)
            return false;

        // An app shortcut (Ctrl+S, Ctrl+E, Ctrl+W...): flush first, then run it.
        var window = Window.GetWindow(this);
        var binding = window?.InputBindings.OfType<InputBinding>().FirstOrDefault(b => b.Gesture?.Matches(window, e) == true);
        if (binding?.Command is null) return false;
        var (command2, parameter, target) = (binding.Command, binding.CommandParameter, binding.CommandTarget);
        _ = RunAfterFlush();
        return true;

        async Task RunAfterFlush()
        {
            await FlushWriteAsync();
            if (command2 is RoutedCommand routed) { if (routed.CanExecute(parameter, target ?? window)) routed.Execute(parameter, target ?? window); }
            else if (command2.CanExecute(parameter)) command2.Execute(parameter);
        }
    }
}
