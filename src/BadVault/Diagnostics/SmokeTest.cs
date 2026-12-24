using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BadVault.ViewModels;
using BadVault.Views;

namespace BadVault.Diagnostics;

/// <summary>
/// <c>BadVault.exe --smoke-test &lt;outDir&gt; &lt;vaultDir&gt;</c>
///
/// Drives the real app through its main screens, saves a screenshot of each, records every
/// binding error, toast and logged exception, writes <c>report.txt</c> and exits with 0 (clean)
/// or 1 (something went wrong). CI runs this on a Windows machine so problems show up there,
/// not on Tom's desktop.
/// </summary>
public static class SmokeTest
{
    public static bool IsActive { get; private set; }
    private static string _outDir = "";
    private static readonly ProblemList Problems = new();

    /// <summary>Problems, with repeats counted instead of stored again.</summary>
    private sealed class ProblemList : IEnumerable<string>
    {
        private readonly List<string> _order = [];
        private readonly Dictionary<string, int> _counts = [];
        public int Count => _order.Count;
        public void Add(string p)
        {
            if (_counts.TryGetValue(p, out int n)) { _counts[p] = n + 1; return; }
            _counts[p] = 1;
            _order.Add(p);
            Progress("PROBLEM: " + p.Split('\n')[0]);
        }
        public IEnumerator<string> GetEnumerator() =>
            _order.Select(p => _counts[p] > 1 ? $"(x{_counts[p]}) {p}" : p).ToList().GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    // ---- progress + watchdog: a hang still produces a report, a log and a screenshot
    private static string _step = "starting";
    private static DateTime _stepStarted = DateTime.UtcNow;
    private static readonly TimeSpan StepLimit = TimeSpan.FromSeconds(75);

    private static void Step(string what)
    {
        _step = what;
        _stepStarted = DateTime.UtcNow;
        Progress("step: " + what);
    }

    private static void Progress(string line)
    {
        try { File.AppendAllText(Path.Combine(_outDir, "progress.txt"), $"[{DateTime.Now:HH:mm:ss.fff}] {line}\n"); } catch { }
    }

    private static void StartWatchdog()
    {
        var t = new Thread(() =>
        {
            while (true)
            {
                Thread.Sleep(2000);
                if (DateTime.UtcNow - _stepStarted < StepLimit) continue;
                lock (Problems) Problems.Add($"HUNG: no progress for {StepLimit.TotalSeconds:0}s during \"{_step}\"");
                try
                {
                    // Whole screen, captured off the UI thread: shows any dialog that might be blocking.
                    var w = GetSystemMetrics(0); var h = GetSystemMetrics(1);
                    var bmp = CaptureScreen(0, 0, w, h);
                    Save(bmp, "HUNG-screen.png");
                }
                catch (Exception ex) { Progress("hang screenshot failed: " + ex.Message); }
                WriteReport(3);
                Environment.Exit(3);
            }
        }) { IsBackground = true, Name = "smoke watchdog" };
        t.Start();
    }

    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    private static readonly List<string> Notes = [];

    /// <summary>Call before any window exists, so binding errors from the first layout are caught too.</summary>
    public static void Enable(string outDir)
    {
        IsActive = true;
        _outDir = Path.GetFullPath(outDir);
        Directory.CreateDirectory(_outDir);
        StartWatchdog();

        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
        PresentationTraceSources.DataBindingSource.Listeners.Add(new BindingErrorListener());
    }

    public static void FatalReport() => WriteReport(2);

    public static void ReportException(string where, Exception? ex)
    {
        if (IsActive) lock (Problems) Problems.Add($"EXCEPTION ({where}): {ex}");
    }

    public static async Task RunAsync(MainWindow window, MainViewModel vm, string vaultDir)
    {
        int exitCode = 1;
        try
        {
            vm.Toast.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(Toast.Message) && vm.Toast.Message is { Length: > 0 } m)
                {
                    lock (Notes) Notes.Add("toast: " + m);
                    if (m.StartsWith('⚠')) lock (Problems) Problems.Add("Error toast: " + m);
                }
            };

            // CI screens are small (1024x768): fit the window so the real screenshots aren't cut off.
            var area = SystemParameters.WorkArea;
            window.WindowState = WindowState.Normal;
            window.Left = area.Left; window.Top = area.Top;
            window.Width = area.Width; window.Height = area.Height;

            await Settle(1500);
            Shot(window, "01-welcome");

            // Work on a copy: the test edits and saves files.
            vaultDir = CopyVault(vaultDir);
            Step("open vault");
            await vm.OpenVaultAsync(vaultDir);
            await Settle(1500);
            Shot(window, "02-vault-explorer");

            foreach (var (file, name, wait) in new[]
            {
                ("Welcome.md", "03-markdown-split", 4000),          // WebView2 needs a moment on first start
                ("Scripts/DoorTrigger.luau", "04-luau", 1200),
                ("Scripts/inventory.lua", "05-lua", 1200),
                ("Scripts/IdeaRanker.cs", "06-csharp", 1200),
                ("Scripts/landing.html", "07-html", 1200),
            })
            {
                string path = Path.Combine(vm.Vault.RootPath ?? vaultDir, file);
                if (!File.Exists(path)) { Problems.Add($"Sample file missing: {file}"); continue; }
                Step("open " + file);
                if (vm.OpenFile(path) is null) Problems.Add($"OpenFile returned null: {file}");
                await Settle(wait);
                Shot(window, name);
            }

            if (vm.OpenFile(Path.Combine(vm.Vault.RootPath ?? vaultDir, "Welcome.md")) is { } md)
            {
                md.ViewMode = ViewMode.Preview;
                await Settle(1500);
                Shot(window, "08-markdown-preview");
                md.ViewMode = ViewMode.Edit;
                await Settle(800);
                Shot(window, "09-markdown-edit");
            }

            vm.Layout.Show("Search");
            vm.SearchQuery = "idea";
            await Settle(1500);
            Shot(window, "10-search");

            vm.Layout.Show("Tags");
            await Settle(800);
            Shot(window, "11-tags");

            vm.Layout.Show("Music");
            await Settle(800);
            Shot(window, "12-music");

            vm.Layout.Show("Explorer");
            vm.Layout.Show("Links");
            await Settle(800);
            Shot(window, "13-links");

            await SafeSavingChecks(window, vm, vaultDir);
            await DockingChecks(window, vm, vaultDir);
            await VideoChecks(window, vm, vaultDir);
            await FocusChecks(window, vm, vaultDir);
            await WriteChecks(window, vm, vaultDir);
            await SketchChecks(window, vm, vaultDir);
            await SketchMouseChecks(vm);
            await SketchPanelChecks(window, vm, vaultDir);
            await ThemeChecks(window, vm, vaultDir);

            window.WindowState = WindowState.Maximized;
            await Settle(1000);
            Shot(window, "14-maximized");

            exitCode = Problems.Count == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            ReportException("smoke test driver", ex);
        }
        finally
        {
            WriteReport(exitCode);
        }
        Environment.Exit(exitCode);
    }

    // ------------------------------------------------------------------

    // ------------------------------------------------------------------ safe saving

    private static void Check(bool ok, string what)
    {
        lock (Notes) Notes.Add((ok ? "ok: " : "FAILED: ") + what);
        if (!ok) lock (Problems) Problems.Add("Check failed: " + what);
    }

    private static async Task SafeSavingChecks(MainWindow window, MainViewModel vm, string vault)
    {
        string welcome = Path.Combine(vault, "Welcome.md");
        var doc = vm.OpenFile(welcome)!;
        bool autoSave = vm.Settings.AutoSave;
        vm.Settings.AutoSave = false;   // so the draft is observable before a save removes it

        // 1. Typing creates a crash-recovery draft.
        doc.Document.Insert(doc.Document.TextLength, "\n\nSmoke test edit one.\n");
        await Settle(2500);
        Check(doc.IsDirty, "editing marks the document dirty");
        Check(vm.Drafts.Exists(welcome), "unsaved edit is mirrored to a draft");

        // 2. Saving is atomic, removes the draft and keeps the previous version in history.
        Check(doc.Save(), "save succeeds");
        Check(!vm.Drafts.Exists(welcome), "saving deletes the draft");
        Check(File.ReadAllText(welcome).Contains("Smoke test edit one."), "saved text is on disk");
        Check(vm.Snapshots.List(welcome).Count >= 1, "the version before the save is in history");

        // 3. A second, forced version so History has something to compare.
        doc.Document.Insert(doc.Document.TextLength, "Smoke test edit two.\n");
        Check(doc.Save("save", forceSnapshot: true), "second save succeeds");
        Check(vm.Snapshots.List(welcome).Count >= 2, "forced snapshot is kept");

        // 4. Undo back to the saved text means there is nothing to recover.
        doc.Document.Insert(0, "x");
        await Settle(2000);
        doc.Document.UndoStack.Undo();
        await Settle(300);
        Check(!doc.IsDirty && !vm.Drafts.Exists(welcome), "undoing to the saved text drops the draft");

        // 5. Crash recovery: a leftover draft comes back as an unsaved, undoable edit.
        string lua = Path.Combine(vault, "Scripts", "inventory.lua");
        foreach (var open in vm.Documents.Where(d => d.FilePath.Equals(lua, StringComparison.OrdinalIgnoreCase)).ToList())
            vm.CloseDocumentCommand.Execute(open);
        string recoveredText = File.ReadAllText(lua) + "\n-- recovered after a crash\n";
        vm.Drafts.Write(new Services.Draft(lua, DateTime.UtcNow, File.GetLastWriteTimeUtc(lua), recoveredText));
        int recovered = vm.RecoverDrafts();
        var luaDoc = vm.Documents.FirstOrDefault(d => d.FilePath.Equals(lua, StringComparison.OrdinalIgnoreCase));
        Check(recovered == 1 && luaDoc is { IsDirty: true } && luaDoc.Document.Text == recoveredText, "a leftover draft is recovered into the editor");
        if (luaDoc is not null)
        {
            luaDoc.Document.UndoStack.Undo();
            Check(!luaDoc.IsDirty, "Ctrl+Z after recovery returns to the saved version");
            luaDoc.Document.UndoStack.Redo();
            luaDoc.Save();
        }
        await Settle(800);
        Shot(window, "15-recovered");

        // 6. History window, both views.
        vm.ActiveDocument = doc;
        var history = new HistoryWindow(doc) { Owner = window };
        history.Show();
        await Settle(1200);
        Shot(history, "16-history-changes");
        history.FullMode.IsChecked = true;
        await Settle(800);
        Shot(history, "17-history-full");
        history.Close();

        // 7. Atomic writes never leave temp files behind.
        var leftovers = Directory.GetFiles(vault, Services.AtomicFile.TempPrefix + "*", SearchOption.AllDirectories);
        Check(leftovers.Length == 0, $"no temp files left in the vault ({leftovers.Length} found)");

        vm.Settings.AutoSave = autoSave;
    }

    // ------------------------------------------------------------------ docking + mini player

    private static async Task DockingChecks(MainWindow window, MainViewModel vm, string vault)
    {
        Step("docking");
        // A pretend track (no audio in CI): enough for the mini player to have something to show.
        string fake = Path.Combine(vault, "Badsaidh - Morvayana Call 6f.mp3");
        vm.Music.AddTracks(new[] { fake });
        var track = vm.Music.Tracks.First(t => t.Path == fake);
        track.Artist = "badsadtom";
        track.DurationSeconds = 186;
        vm.Music.CurrentTrack = track;
        await Settle(800);
        Check(vm.IsMiniPlayerVisible && window.MiniPlayerBar.IsVisible, "the mini player shows once there is a track");

        vm.MovePanel("Music", Services.DockSide.Right);
        await Settle(1000);
        Check(vm.Layout.SideOf("Music") == Services.DockSide.Right, "Music docks on the right");
        Check(window.RightHost.Content is Views.Panels.MusicPanel, "the right side shows the Music panel");
        Check(vm.RightPanels.Any(t => t.Id == "Music"), "the right activity bar has a Music icon");
        Shot(window, "19-music-right");

        vm.MovePanel("Music", Services.DockSide.Floating);
        await Settle(1200);
        var popped = window.Dock.FloatingWindows.FirstOrDefault(w => w.PanelId == "Music");
        Check(popped is { IsVisible: true } && popped.Panel is Views.Panels.MusicPanel, "Music pops out into its own window");
        Check(!(window.RightHost.Content is Views.Panels.MusicPanel), "the popped-out panel left the right side");
        Shot(window, "20-music-popped-out");

        popped?.Close(); // like the user pressing ✕: back where it came from
        await Settle(800);
        Check(vm.Layout.SideOf("Music") == Services.DockSide.Right, "closing the pop-out docks Music back on the right");

        vm.MovePanel("Music", Services.DockSide.Left);
        vm.Layout.Show("Explorer");
        vm.Layout.Show("Outline");
        await Settle(600);
        Check(window.LeftHost.Content is Views.Panels.ExplorerPanel, "Explorer is back on the left");

        vm.ToggleMiniPlayerCommand.Execute(null);
        await Settle(600);
        Check(!window.MiniPlayerBar.IsVisible && vm.IsMiniPlayerHidden, "✕ hides the mini player, ♫ waits in the status bar");
        Shot(window, "21-mini-player-hidden");
        vm.ToggleMiniPlayerCommand.Execute(null);
        await Settle(600);
        Check(window.MiniPlayerBar.IsVisible, "♫ brings the mini player back");

        double w0 = window.Width;
        window.Width = 760;
        await Settle(900);
        Check(!window.RightPanel.IsVisible && window.Sidebar.IsVisible, "a narrow window folds the right side away and keeps the left");
        Shot(window, "22-mini-player-narrow");
        window.Width = w0;
        await Settle(600);
        Check(window.RightPanel.IsVisible, "widening the window brings the right side back");

        await MusicQueueChecks(window, vm, vault);
    }

    /// <summary>The Video panel. BADVAULT_SMOKE_VIDEO is a small clip; a PC that can't play it has to say so properly.</summary>
    private static async Task VideoChecks(MainWindow window, MainViewModel vm, string vault)
    {
        Step("video");
        var video = vm.Video;
        vm.Layout.Show("Video");
        await Settle(600);
        Check(window.RightHost.Content is Views.Panels.VideoPanel && video.IsEmpty, "the Video panel is on the right, empty");
        Shot(window, "23a-video-empty");

        if (Environment.GetEnvironmentVariable("BADVAULT_SMOKE_VIDEO") is not { Length: > 0 } sample || !File.Exists(sample))
        {
            lock (Notes) Notes.Add("no sample video: playing is not checked");
            vm.Layout.Show("Outline");
            return;
        }
        string clip = Path.Combine(vault, "clip.mp4");
        File.Copy(sample, clip, overwrite: true);
        string subs = Path.ChangeExtension(clip, ".srt");
        File.WriteAllText(subs, "1\n00:00:00,000 --> 00:00:10,000\nSubtitles from clip.srt\n");
        video.IsMuted = true;
        vm.Layout.Show("Outline");
        vm.OpenFile(clip);
        for (int i = 0; i < 100 && !video.HasProblem && video.Engine.FramesShown < 5; i++) await Settle(100);
        Check(vm.Layout.IsVisible("Video"), "opening a video shows its panel");
        Shot(window, "23b-video");
        if (video.HasProblem) lock (Notes) Notes.Add("this PC can't play the sample: " + video.Problem);
        else
        {
            Check(video.Engine.FramesShown >= 5 && video.Duration > 3, $"the video plays ({video.Engine.FramesShown} frames, drawn {video.Engine.Drawn})");
            Check(vm.VideoHasMediaKeys, "the video has the media keys");
            Check(video.Subtitle?.Name == "clip.srt" && video.SubtitleText == "Subtitles from clip.srt", $"the subtitle file next to it shows by itself ({video.SubtitleText})");
            var smtc = typeof(MainWindow).GetField("_mediaControls", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(window) is { } controls
                ? controls.GetType().GetField("_smtc", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(controls) as Windows.Media.SystemMediaTransportControls
                : null;
            if (smtc is null) lock (Notes) Notes.Add("no Windows media controls here: the overlay is not checked");
            else Check(smtc.DisplayUpdater.Type == Windows.Media.MediaPlaybackType.Video && smtc.DisplayUpdater.VideoProperties.Title == "clip"
                       && smtc.PlaybackStatus == Windows.Media.MediaPlaybackStatus.Playing, $"Windows' overlay shows the video ({smtc.DisplayUpdater.Type}, {smtc.PlaybackStatus})");
            video.Pause();
            video.Position = 1;
            video.Play();
            vm.MovePanel("Video", Services.DockSide.Floating);
            await Settle(1000);
            Check(video.IsPlaying, "it plays on while the panel moves to its own window");
            Shot(window, "23c-video-popped-out");
            video.StayOnTop = true;
            await Settle(400);
            var own = window.Dock.FloatingWindows.FirstOrDefault(w => w.PanelId == "Video");
            Check(own is { Topmost: true, Owner: null }, "the pin keeps the pop-out above other programs");
            window.WindowState = WindowState.Minimized;
            await Settle(800);
            Check(own is { IsVisible: true } && video.IsPlaying, "a pinned pop-out stays while BadVault is minimized");
            window.WindowState = WindowState.Normal;
            window.Activate();
            await Settle(600);
            video.StayOnTop = false;
            await Settle(300);
            Check(own is { Topmost: false } && ReferenceEquals(own.Owner, window), "unpinned it belongs to the main window again");

            int panelDrawn = video.Engine.Drawn.Width;
            video.ToggleFullScreen();
            await Settle(1200);
            var full = Views.VideoFullScreen.Current;
            Check(full is { IsVisible: true } && video.IsFullScreen, "full screen opens");
            Check(full is not null && full.ActualWidth >= SystemParameters.PrimaryScreenWidth - 1 && full.ActualHeight >= SystemParameters.PrimaryScreenHeight - 1,
                  $"it covers the whole screen ({full?.ActualWidth}x{full?.ActualHeight})");
            Check(video.Engine.Drawn.Width == (int)video.PictureWidth, $"frames are drawn at the video's full size ({panelDrawn} -> {video.Engine.Drawn})");
            Shot(window, "23d-video-full-screen");
            Check(full is not null && full.Screen.SubtitleLift > 30, $"the subtitles go up above the controls ({full?.Screen.SubtitleLift})");
            video.Play();
            await Settle(3600);
            Check(full is { AreControlsShown: false }, "the controls fade away while it plays");
            Shot(window, "23e-video-full-screen-quiet");
            Check(full is not null && full.Screen.SubtitleLift == 0, "and down again when they fade");
            video.HandleKey(System.Windows.Input.Key.Escape, System.Windows.Input.ModifierKeys.None);
            await Settle(800);
            Check(Views.VideoFullScreen.Current is null && !video.IsFullScreen && video.Engine.Drawn.Width == panelDrawn, "Esc leaves it, and the frames are small again");
            video.Play();
            vm.MovePanel("Video", Services.DockSide.Right);
            await Settle(400);
            Check(video.IsPlaying, "and back");
            vm.Layout.Show("Outline");
            await Settle(500);
            Check(!video.IsPlaying && video.HasVideo, "hiding the panel pauses the video");
        }
        Check(video.Recent.Count == 0 || !video.Recent.Any(r => r.Path == clip), "the open video isn't in its own recent list");
        if (!video.HasProblem) await VideoNoteChecks(window, vm, vault, clip);

        // A file neither of Windows' players can read: told plainly, after the second try, with nothing left behind.
        string junk = Path.Combine(vault, "junk.mp4");
        File.WriteAllBytes(junk, Enumerable.Range(0, 50_000).Select(i => (byte)(i * 7)).ToArray());
        video.Open(junk);
        for (int i = 0; i < 150 && !video.HasProblem; i++) await Settle(100);
        Check(video.HasProblem && !video.IsOlderPlayer, $"a file that isn't a video says so ({video.Problem})");
        Shot(window, "23g-video-cant");
        video.Open(clip);
        await Settle(800);
        File.Delete(junk);
        video.Close();
        Check(video.Recent.Any(r => r.Path == clip) && vm.Settings.LastVideo is null && !vm.VideoHasMediaKeys, "put away: it's in recently watched, and the media keys are the music's again");
        Shot(window, "23f-video-recent");
        vm.Layout.Show("Outline");
        File.Delete(clip);
        File.Delete(subs);
        await Settle(400);
    }

    /// <summary>The Sketchpad: open it for a note, draw, put it in, and from Write's toolbar.</summary>
    private static async Task SketchChecks(MainWindow window, MainViewModel vm, string vault)
    {
        Step("sketchpad");
        var doc = vm.OpenFile(Path.Combine(vault, "Welcome.md"));
        if (doc is null) { Problems.Add("Sketch: couldn't open Welcome.md"); return; }
        bool autoSave = vm.Settings.AutoSave;
        vm.Settings.AutoSave = false;
        doc.ViewMode = ViewMode.Split;
        await Settle(800);
        if (doc.IsDirty) doc.Save();
        string original = doc.Document.Text;

        // The cursor in the middle of a line: the sketch goes under it, the line stays whole.
        var lines = doc.Document.Lines.Select(l => doc.Document.GetText(l)).ToList();
        int target = lines.FindIndex(l => l.Contains("Link notes with double brackets")) + 1;
        if (target > 0) ((DocumentView)doc.Host!).GoTo(target, 8);
        vm.InsertSketchCommand.Execute(null);
        await Settle(1000);
        var sketch = SketchWindow.Current;
        Check(sketch is { IsVisible: true } && sketch.ViewModel.CanPutInNote, "Ctrl+Alt+D opens the Sketchpad, for the note in front");
        if (sketch is null) return;
        var pad = sketch.ViewModel;
        void Line(params (double X, double Y)[] points)
        {
            pad.Strokes.Add(new System.Windows.Ink.Stroke(new System.Windows.Input.StylusPointCollection(
                points.Select(p => new System.Windows.Input.StylusPoint(p.X, p.Y))), pad.DrawingAttributes));
            pad.Commit();
        }
        Line((60, 80), (160, 60), (260, 120), (320, 220));
        pad.Color = ViewModels.SketchViewModel.Colors[2];
        pad.WidthIndex = 2;
        Line((80, 260), (380, 250));
        pad.Tool = ViewModels.SketchTool.Highlighter;
        pad.Color = ViewModels.SketchViewModel.Colors[4];
        Line((70, 160), (400, 170));
        await Settle(600);
        Check(sketch.InkSurface.Strokes.Count == 3 && pad.CanUndo, "lines drawn on the paper show in it");
        Shot(sketch, "31-sketchpad");

        pad.PutInNoteCommand.Execute(null);
        await Settle(1200);
        var link = System.Text.RegularExpressions.Regex.Match(doc.Document.Text, @"!\[\[(Sketch [^\]]+\.png)\]\]");
        string file = link.Success ? Path.Combine(vault, vm.Settings.AttachmentsFolder, link.Groups[1].Value) : "";
        var after = doc.Document.Lines.Select(l => doc.Document.GetText(l)).ToList();
        Check(target > 0 && after[target - 1] == lines[target - 1] && after[target] == link.Value,
              $"it goes under the cursor's line, which stays whole ({(target > 0 && target < after.Count ? after[target] : "?")})");
        Check(SketchWindow.Current is null && link.Success && File.Exists(file)
              && Services.Sketch.SketchFile.ReadStrokes(File.ReadAllBytes(file)) is { } inside && inside.Info.Paper == "White",
              $"Put in the note: the window closes, the PNG has its strokes, and the note has {link.Value}");
        var view = (DocumentView)doc.Host!;
        string? img = null;
        for (int i = 0; i < 20 && img is not "true"; i++) { await Settle(250); img = await view.PreviewEvalAsync("[...document.images].some(i => i.src.includes('Sketch') && i.complete && i.naturalWidth > 100)"); }
        Check(img == "true", "the preview shows the sketch");
        Shot(window, "32-sketch-in-note");
        string photo = await SketchAgainChecks(window, vm, doc, view, vault, file);

        // From Write's toolbar.
        doc.ViewMode = ViewMode.Write;
        for (int i = 0; i < 40 && !view.IsWriteReady; i++) await Settle(250);
        await Settle(600);
        await view.WriteEvalAsync("document.querySelector('.bv-toolbar [data-cmd=sketch]').dispatchEvent(new MouseEvent('mousedown', { bubbles: true, cancelable: true, button: 0 }))");
        for (int i = 0; i < 20 && SketchWindow.Current is null; i++) await Settle(250);
        Check(SketchWindow.Current is { IsVisible: true }, "Write's sketch button opens it too");
        SketchWindow.Current?.Close(); // nothing drawn: closes without asking
        await Settle(500);
        Check(SketchWindow.Current is null, "with nothing drawn it closes at once");

        doc.ViewMode = ViewMode.Split;
        while (doc.Document.UndoStack.CanUndo && doc.Document.Text != original) doc.Document.UndoStack.Undo();
        Check(doc.Document.Text == original, "undo takes the sketch out of the note");
        await Settle(800);
        foreach (string f in new[] { file, photo, Path.Combine(vault, "photo smoke (sketch).png") })
            try { File.Delete(f); } catch (IOException) { }
        vm.Settings.AutoSave = autoSave;
    }

    /// <summary>The Sketchpad as a panel, and moving it to its window and back with what's drawn.</summary>
    private static async Task SketchPanelChecks(MainWindow window, MainViewModel vm, string vault)
    {
        Step("sketchpad panel");
        var doc = vm.OpenFile(Path.Combine(vault, "Welcome.md"));
        if (doc is null) { Problems.Add("Sketch panel: couldn't open Welcome.md"); return; }
        bool autoSave = vm.Settings.AutoSave;
        vm.Settings.AutoSave = false;
        doc.ViewMode = ViewMode.Split;
        await Settle(600);
        if (doc.IsDirty) doc.Save();
        string original = doc.Document.Text;

        vm.Layout.Show("Sketch");
        await Settle(800);
        var panel = window.RightHost.Content as Views.Panels.SketchPanel;
        Check(panel?.Pad is not null && Sketchpad.Window is null, "the Sketchpad docks on the right");
        if (panel?.Pad is not { } pad) return;
        vm.InsertSketchCommand.Execute(null);
        await Settle(500);
        Check(Sketchpad.Window is null && pad.InkSurface.IsKeyboardFocusWithin, "Ctrl+Alt+D goes to the panel when it's in sight");
        pad.ViewModel.Color = ViewModels.SketchViewModel.Colors[0];
        pad.ViewModel.AddShape(Services.Sketch.ShapeKind.Box, new(30, 30), new(170, 110));
        pad.ViewModel.AddShape(Services.Sketch.ShapeKind.Arrow, new(100, 110), new(100, 190));
        await Settle(500);
        Shot(window, "35-sketch-panel");

        Sketchpad.Move();
        await Settle(900);
        Check(Sketchpad.Window is { IsVisible: true } big && ReferenceEquals(big.ViewModel, pad.ViewModel) && big.InkSurface.Strokes.Count == 2 && panel.Pad is null, "into its window, with what's drawn");
        if (Sketchpad.Window is { } own) Shot(own, "36-sketch-window-dark");
        Sketchpad.Move();
        await Settle(900);
        Check(Sketchpad.Window is null && ReferenceEquals(panel.Pad, pad) && pad.InkSurface.Strokes.Count == 2, "and back into the panel");

        vm.Layout.Show("Outline");
        await Settle(400);
        vm.InsertSketchCommand.Execute(null);
        await Settle(700);
        Check(Sketchpad.Window is null && vm.Layout.IsVisible("Sketch") && pad.IsVisible && pad.InkSurface.Strokes.Count == 2, "hidden with something drawn: Ctrl+Alt+D brings it back");

        pad.ViewModel.PutInNoteCommand.Execute(null);
        await Settle(900);
        var link = System.Text.RegularExpressions.Regex.Match(doc.Document.Text, @"!\[\[(Sketch [^\]]+\.png)\]\]");
        Check(link.Success && pad.InkSurface.Strokes.Count == 0 && pad.IsVisible && !pad.ViewModel.CanUndo, "put in the note: the panel has a new sheet");
        vm.Layout.Show("Outline");
        await Settle(400);
        vm.InsertSketchCommand.Execute(null);
        await Settle(800);
        Check(Sketchpad.Window is { IsVisible: true }, "with the panel out of sight it opens in its window");
        Sketchpad.Window?.Close();
        await Settle(400);
        vm.Layout.Show("Sketch");
        await Settle(600);
        Check(panel.Pad is not null, "and the panel has a pad again after that");
        vm.Layout.Show("Outline");

        while (doc.Document.UndoStack.CanUndo && doc.Document.Text != original) doc.Document.UndoStack.Undo();
        await Settle(500);
        if (link.Success) try { File.Delete(Path.Combine(vault, vm.Settings.AttachmentsFolder, link.Groups[1].Value)); } catch (IOException) { }
        vm.Settings.AutoSave = autoSave;
    }

    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out CursorPoint p);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
    [StructLayout(LayoutKind.Sequential)] private struct CursorPoint { public int X, Y; }

    /// <summary>The Sketchpad's tools with the real mouse pointer: only CI runs this, never somebody's desktop.</summary>
    private static async Task SketchMouseChecks(MainViewModel vm)
    {
        Step("sketchpad with the mouse");
        vm.InsertSketchCommand.Execute(null);
        await Settle(1000);
        if (SketchWindow.Current is not { } sketch) { Problems.Add("Sketch mouse: no window"); return; }
        sketch.Activate();
        await Settle(400);
        var pad = sketch.ViewModel;
        var ink = sketch.InkSurface;
        pad.Grid = false;

        void Move(double x, double y) { var p = ink.PointToScreen(new Point(x, y)); SetCursorPos((int)p.X, (int)p.Y); }
        async Task Drag(params (double X, double Y)[] way)
        {
            Move(way[0].X, way[0].Y);
            await Settle(60);
            mouse_event(2 /* left down */, 0, 0, 0, UIntPtr.Zero);
            await Settle(60);
            for (int i = 1; i < way.Length; i++)
                for (int k = 1; k <= 10; k++)
                {
                    Move(way[i - 1].X + (way[i].X - way[i - 1].X) * k / 10, way[i - 1].Y + (way[i].Y - way[i - 1].Y) * k / 10);
                    await Settle(15);
                }
        }
        async Task Up() { mouse_event(4 /* left up */, 0, 0, 0, UIntPtr.Zero); await Settle(300); }
        async Task Click(double x, double y) { await Drag((x, y)); await Up(); }

        Move(50, 50);
        await Settle(100);
        var want = ink.PointToScreen(new Point(50, 50));
        if (!GetCursorPos(out var at) || Math.Abs(at.X - want.X) > 2 || Math.Abs(at.Y - want.Y) > 2)
        {
            lock (Notes) Notes.Add("the mouse can't be moved here: drawing with it is not checked");
            sketch.Close();
            return;
        }

        pad.Tool = ViewModels.SketchTool.Box;
        await Drag((60, 60), (260, 180));
        await Up();
        Check(pad.Strokes.Count == 1 && pad.Strokes[0].StylusPoints.Count == 5 && Math.Abs(pad.Strokes[0].GetBounds().Width - 204) < 6, $"dragging draws a box ({(pad.HasDrawing ? pad.Strokes[0].GetBounds() : default)})");

        pad.Tool = ViewModels.SketchTool.Pen;
        await Drag((80, 260), (140, 268), (200, 257), (270, 266), (340, 262));
        int hand = pad.Strokes.Count;
        await Settle(1000);
        await Up();
        Check(hand == 1 && pad.Strokes.Count == 2 && pad.Strokes[1].StylusPoints.Count == 2, $"a line held still at its end becomes straight ({(pad.Strokes.Count > 1 ? pad.Strokes[1].StylusPoints.Count : 0)} points)");
        pad.Undo();
        Check(pad.Strokes.Count == 2 && pad.Strokes[1].StylusPoints.Count > 10, "undo gives the hand's line back");
        pad.Redo();
        await Drag((80, 330), (200, 310), (330, 350));
        await Up();
        Check(pad.Strokes.Count == 3 && pad.Strokes[2].StylusPoints.Count > 10, "without holding still it stays as drawn");

        pad.Tool = ViewModels.SketchTool.Text;
        await Click(400, 80);
        Check(sketch.TextEditor is { IsKeyboardFocused: true }, "a click with the text tool: somewhere to write");
        if (sketch.TextEditor is { } box) box.Text = "Hello there";
        await Settle(200);
        await Click(420, 300);
        Services.Sketch.SketchText? Text() => pad.Strokes.OfType<Services.Sketch.SketchText>().SingleOrDefault();
        Check(sketch.TextEditor is null && Text() is { Text: "Hello there" }, "a click elsewhere: it's on the paper");
        if (Text() is not { } text) { pad.Discard(); sketch.CloseKeepingDraft(); return; }
        Shot(sketch, "34-sketch-shapes");

        pad.Tool = ViewModels.SketchTool.Lasso;
        var middle = new Point(text.Box.X + text.Box.Width / 2, text.Box.Y + text.Box.Height / 2);
        await Click(middle.X, middle.Y);
        await Settle(200);
        Check(ink.GetSelectedStrokes().Contains(text), "a click with the lasso picks the text by its words");
        double left = text.Box.X;
        await Drag((middle.X, middle.Y), (middle.X + 60, middle.Y + 90));
        await Up();
        Check(Text() is { } moved && Math.Abs(moved.Box.X - left - 60) < 4, $"and it can be dragged away ({Text()?.Box.X - left:0})");

        pad.Tool = ViewModels.SketchTool.Eraser;
        int before = pad.Strokes.Count;
        if (Text() is { } gone) await Click(gone.Box.X + gone.Box.Width / 2, gone.Box.Y + gone.Box.Height / 2);
        Check(pad.Strokes.Count == before - 1 && Text() is null, "the eraser takes it away");
        pad.Discard();
        sketch.Close();
        await Settle(400);
        Check(SketchWindow.Current is null, "the Sketchpad closes");
    }

    /// <summary>Double-click in the preview: a sketch opens with its lines, a picture to draw on. Returns the picture's file.</summary>
    private static async Task<string> SketchAgainChecks(MainWindow window, MainViewModel vm, DocumentViewModel doc, DocumentView view, string vault, string sketchFile)
    {
        async Task<SketchWindow?> DoubleClick(string images, int nth)
        {
            await view.PreviewEvalAsync($"[...document.images].filter(i => decodeURIComponent(i.src).includes('{images}'))[{nth}]?.dispatchEvent(new MouseEvent('dblclick', {{ bubbles: true }}))");
            for (int i = 0; i < 20 && SketchWindow.Current is null; i++) await Settle(150);
            await Settle(400);
            return SketchWindow.Current;
        }
        static void Line(ViewModels.SketchViewModel pad, double x1, double y1, double x2, double y2)
        {
            pad.Strokes.Add(new System.Windows.Ink.Stroke(new System.Windows.Input.StylusPointCollection(
                [new System.Windows.Input.StylusPoint(x1, y1), new System.Windows.Input.StylusPoint(x2, y2)]), pad.DrawingAttributes));
            pad.Commit();
        }

        const string address = "[...document.images].find(i => i.src.includes('Sketch'))?.src";
        string? before = await view.PreviewEvalAsync(address);
        var again = await DoubleClick("Sketch", 0);
        Check(again is not null && again.InkSurface.Strokes.Count == 3 && again.ViewModel.PrimaryText == "Save", "double-click on the sketch in the preview: all its lines are back");
        if (again is not null)
        {
            again.ViewModel.Tool = ViewModels.SketchTool.Pen;
            Line(again.ViewModel, 100, 300, 420, 320);
            again.ViewModel.PrimaryCommand.Execute(null);
        }
        string? now = null;
        for (int i = 0; i < 20 && (now = await view.PreviewEvalAsync(address)) == before; i++) await Settle(200);
        Check(SketchWindow.Current is null && now != before && Services.Sketch.SketchSource.Open(sketchFile).Strokes!.Count == 4, "saved into the same file, and the preview shows the new one");

        // A picture that's in the note twice: only the one that was double-clicked changes, though the note is written in meanwhile.
        string photo = Path.Combine(vault, "photo smoke.png");
        var pixels = Enumerable.Repeat((byte)200, 400 * 240 * 4).ToArray();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(400, 240, 96, 96, PixelFormats.Bgr32, null, pixels, 1600)));
        using (var stream = File.Create(photo)) encoder.Save(stream);
        byte[] original = File.ReadAllBytes(photo);
        doc.Document.Insert(doc.Document.TextLength, "\n\n![[photo smoke.png]] ![[photo smoke.png|120]]\n");
        for (int i = 0; i < 20 && await view.PreviewEvalAsync("[...document.images].filter(i => i.src.includes('photo')).length") != "2"; i++) await Settle(200);
        var on = await DoubleClick("photo smoke", 1);
        Check(on is not null && on.ViewModel.Paper.IsPicture && on.ViewModel.PrimaryText == "Save a copy", "double-click on a picture: it's the paper");
        if (on is not null)
        {
            on.ViewModel.Color = ViewModels.SketchViewModel.Colors[2];
            Line(on.ViewModel, 40, 40, 360, 200);
            doc.Document.Insert(0, "Written meanwhile. ");
            await Settle(400);
            Shot(on, "33-sketch-on-picture");
            on.ViewModel.PrimaryCommand.Execute(null);
            await Settle(1000);
        }
        Check(doc.Document.Text.Contains("![[photo smoke.png]] ![[photo smoke (sketch).png|120]]") && File.ReadAllBytes(photo).SequenceEqual(original),
              "a copy is saved, that one link shows it, and the picture itself is untouched");

        doc.ViewMode = ViewMode.Write;
        for (int i = 0; i < 40 && !view.IsWriteReady; i++) await Settle(250);
        await Settle(600);
        await view.WriteEvalAsync("window.chrome.webview.postMessage({ type: 'picture', target: 'photo smoke (sketch).png', wiki: true, nth: 0 })");
        for (int i = 0; i < 20 && SketchWindow.Current is null; i++) await Settle(150);
        Check(SketchWindow.Current?.ViewModel is { Strokes.Count: 1, Paper.IsPicture: true }, "from Write the drawn-on picture opens with its line");
        SketchWindow.Current?.Close();
        doc.ViewMode = ViewMode.Split;
        await Settle(500);
        return photo;
    }

    /// <summary>Time links and pictures from the video into a note, in the editor and in Write, and following them.</summary>
    private static async Task VideoNoteChecks(MainWindow window, MainViewModel vm, string vault, string clip)
    {
        Step("video and notes");
        var video = vm.Video;
        var doc = vm.OpenFile(Path.Combine(vault, "Welcome.md"));
        if (doc is null) { Problems.Add("Video notes: couldn't open Welcome.md"); return; }
        bool autoSave = vm.Settings.AutoSave;
        vm.Settings.AutoSave = false;
        doc.ViewMode = ViewMode.Split;
        vm.Layout.Show("Video");
        await Settle(1000);
        if (doc.IsDirty) doc.Save();
        string original = doc.Document.Text;
        var view = (DocumentView)doc.Host!;

        // In the editor, with a word selected: the link goes after it, and the keyboard stays with the video.
        doc.Document.Insert(doc.Document.TextLength, "\nSmoke note");
        view.GoTo(doc.Document.LineCount, 7, 4);
        video.Pause();
        video.Position = 2;
        await Settle(500);
        window.RightHost.Focusable = true;
        window.RightHost.Focus();
        vm.LinkMomentCommand.Execute(null);
        vm.LinkMomentCommand.Execute(null);
        Check(doc.Document.Text.EndsWith("Smoke note [0:02](clip.mp4#t=2) [0:02](clip.mp4#t=2) "), $"time links go into the note ({doc.Document.Text[^60..]})");
        Check(window.RightHost.IsKeyboardFocused, "and the keyboard stays where it was");
        await vm.PictureMomentCommand.ExecuteAsync(null);
        string picture = Path.Combine(vault, vm.Settings.AttachmentsFolder, "clip 0.02.png");
        Check(File.Exists(picture) && doc.Document.Text.TrimEnd().EndsWith("\n![[clip 0.02.png]]"), "a picture of the moment is saved and put on its own line");
        await Settle(1500);
        Shot(window, "23h-video-note");

        // Clicking the link in the preview, for real.
        video.Close();
        for (int i = 0; i < 20 && await view.PreviewEvalAsync("!!document.querySelector('a[href*=\"clip.mp4\"]')") != "true"; i++) await Settle(250);
        await view.PreviewEvalAsync("document.querySelector('a[href*=\"clip.mp4\"]').click()");
        for (int i = 0; i < 50 && video.Duration <= 0; i++) await Settle(100);
        await Settle(300);
        Check(video.FilePath == clip && video.CurrentSeconds is >= 1.9 and < 4, $"clicking it in the preview opens the video there ({video.CurrentSeconds:0.0})");
        view.FollowMarkdownLink("clip.mp4#t=1");
        video.Pause();
        await Settle(400);
        Check(video.CurrentSeconds is >= 0.9 and < 2, $"with the video open it jumps ({video.CurrentSeconds:0.0})");

        // Write mode.
        doc.ViewMode = ViewMode.Write;
        for (int i = 0; i < 40 && !view.IsWriteReady; i++) await Settle(250);
        await Settle(800);
        video.Position = 3;
        await Settle(300);
        Check(await view.WriteEvalAsync("bv.select('Smoke note')") == "true", "Write shows the note with the links");
        vm.LinkMomentCommand.Execute(null);
        await Settle(200);
        vm.LinkMomentCommand.Execute(null);
        await Settle(200);
        await view.FlushWriteAsync();
        Check(doc.Document.Text.Contains("Smoke note [0:03](clip.mp4#t=3) [0:03](clip.mp4#t=3) [0:02](clip.mp4#t=2)"), "time links are real links in Write too");
        Shot(window, "23i-video-note-write");

        doc.ViewMode = ViewMode.Split;
        while (doc.Document.UndoStack.CanUndo && doc.Document.Text != original) doc.Document.UndoStack.Undo();
        Check(doc.Document.Text == original, "undo takes it all out again");
        try { File.Delete(picture); } catch (IOException) { } // the preview may still hold it
        vm.Settings.AutoSave = autoSave;
        window.RightHost.Focusable = false;
        await Settle(400);
    }

    /// <summary>Up next: Play next / Add to queue, the queue view, reordering. No audio needed.</summary>
    private static async Task MusicQueueChecks(MainWindow window, MainViewModel vm, string vault)
    {
        Step("music up next");
        var music = vm.Music;
        string[] names = { "Neon Rain", "Static Bloom", "Glass Harbour" };
        music.AddTracks(names.Select(n => Path.Combine(vault, n + ".mp3")));
        var songs = names.Select(n => music.Tracks.First(t => t.Title == n)).ToList();

        vm.Layout.Show("Music");
        await Settle(800);
        var panel = window.LeftHost.Content as Views.Panels.MusicPanel;
        Check(panel is not null, "the Music panel is showing for the queue checks");

        music.AddToQueue(songs[0]);
        music.AddToQueue(songs[1]);
        music.PlayNext(songs[2]);
        Check(music.UpNext.Select(t => t.Title).SequenceEqual(new[] { "Glass Harbour", "Neon Rain", "Static Bloom" }),
              "Play next goes to the front, Add to up next to the end");
        Check(music.UpNextLabel == "Up next · 3", $"the switch counts the queue ({music.UpNextLabel})");

        music.ShowQueue = true;
        await Settle(600);
        var queueList = panel?.FindName("QueueList") as System.Windows.Controls.ListBox;
        var trackList = panel?.FindName("TrackList") as System.Windows.Controls.ListBox;
        Check(queueList is { IsVisible: true } && trackList is { IsVisible: false }, "Up next swaps the song list for the queue");
        Check(queueList?.Items.Count == 3, "the queue view lists the three songs");
        Shot(window, "22b-music-up-next");

        music.MoveInQueue(0, 2);
        Check(music.UpNext[2].Title == "Glass Harbour", "moving a queued song reorders up next");
        Check(vm.Settings.UpNext.Count == 3 && vm.Settings.UpNext[2].EndsWith("Glass Harbour.mp3"), "up next is remembered in settings");

        music.ClearQueue();
        await Settle(400);
        Check(!music.HasQueue && music.IsQueueEmptyShown, "Clear empties up next and shows the hint");
        music.ShowQueue = false;
        await Settle(400);

        Step("music library");
        string folder = Path.Combine(Path.GetDirectoryName(vault) ?? vault, "bv-smoke-music-" + Environment.ProcessId);
        try
        {
            Directory.CreateDirectory(Path.Combine(folder, "sub"));
            foreach (var n in new[] { "b.mp3", "a.mp3", "sub/c.mp3", "cover.jpg" }) File.WriteAllText(Path.Combine(folder, n), "not really audio");
            string[] InFolder() => music.Tracks.Where(t => t.Path.StartsWith(folder)).Select(t => t.Title).ToArray();
            int loose = music.Tracks.Count;
            await music.AddFolderAsync(folder);
            Check(InFolder().SequenceEqual(new[] { "a", "b", "c" }), $"a music folder is scanned, sorted ({string.Join(",", InFolder())})");
            Check(music.Tracks.Count == loose + 3, "loose songs stay in the list");
            var b = music.Tracks.First(t => t.Title == "b");
            File.Delete(Path.Combine(folder, "a.mp3"));
            File.WriteAllText(Path.Combine(folder, "aa.mp3"), "new");
            await music.Rescan();
            Check(InFolder().SequenceEqual(new[] { "aa", "b", "c" }), $"a rescan finds new and deleted songs ({string.Join(",", InFolder())})");
            Check(music.Tracks.Contains(b), "songs that didn't change are left alone");
            Check(File.Exists(Path.Combine(Services.AppSettings.AppDataDir, "music.json")) && music.ScanText == "", "the library is saved and the progress line is gone");

            music.GroupByCommand.Execute(Services.SongGrouping.Folder);
            string[] Rows() => music.Rows.Select(r => r is Services.SongGroup g ? "#" + g.Label : ((TrackViewModel)r).Title).ToArray();
            string root = Path.GetFileName(folder);
            Check(Rows().SkipWhile(r => r != "#" + root).Take(5).SequenceEqual(new[] { "#" + root, "aa", "b", "#sub", "c" }), $"songs group by folder ({string.Join(",", Rows())})");
            music.ToggleGroup(music.Rows.OfType<Services.SongGroup>().First(g => g.Label == root));
            Check(!Rows().Contains("aa") && Rows().Contains("c"), "a heading folds its songs up");
            music.Filter = "aa";
            Check(Rows().SequenceEqual(new[] { "#" + root, "aa" }), "filtering looks inside folded groups");
            music.Filter = "";
            await Settle(400);
            Shot(window, "22e-music-folders");
            music.GroupByCommand.Execute(Services.SongGrouping.None);
            music.SortByCommand.Execute(Services.SongSort.Title);
            Check(Rows().SequenceEqual(Rows().OrderBy(r => r, StringComparer.CurrentCultureIgnoreCase)) && vm.Settings.MusicSort == "Title", $"songs sort by title ({string.Join(",", Rows())})");

            var c = music.Tracks.First(t => t.Title == "c");
            music.Rate(new[] { c }, 5);
            music.Rate(new[] { b }, 3);
            music.SortByCommand.Execute(Services.SongSort.Rating);
            Check(Rows().Take(2).SequenceEqual(new[] { "c", "b" }), "rated songs sort by their stars");
            music.CurrentRating = 4;
            Check(music.CurrentTrack!.Rating == 4 && panel?.FindName("Stars") is Controls.RatingStars { Value: 4 }, "the playing song can be rated");
            await Settle(300);
            Shot(window, "22f-music-ratings");
            File.Move(Path.Combine(folder, "sub", "c.mp3"), Path.Combine(folder, "c.mp3"));
            await music.Rescan();
            Check(music.Tracks.First(t => t.Title == "c").Rating == 5, "a moved song keeps its stars");
            music.SortByCommand.Execute(Services.SongSort.File);

            music.ScanText = "Reading songs: 1,200 of 9,500";
            music.ScanFraction = 0.13;
            await Settle(300);
            Shot(window, "22d-music-scan");
            music.ScanText = "";
        }
        finally
        {
            vm.Settings.MusicFolders.Clear();
            await music.Rescan();
            try { Directory.Delete(folder, true); } catch { }
        }

        Step("playlists");
        var lists = music.Playlists;
        Check(lists.Items.Count == 5 && lists.Items.All(i => i.IsSmart), "a new user starts with five smart collections");
        var mix = lists.Create("Smoke mix", songs);
        music.ShowPlaylists = true;
        await Settle(500);
        var listOfLists = panel?.FindName("ListOfLists") as System.Windows.Controls.ListBox;
        Check(listOfLists is { IsVisible: true } && trackList is { IsVisible: false } && lists.Items[0] == mix && mix.Count == 3, "the Playlists page lists them, playlists first");
        Shot(window, "22g-playlists");
        music.Open(mix);
        await Settle(400);
        string[] Open() => music.Rows.OfType<TrackViewModel>().Select(t => t.Title).ToArray();
        Check(trackList is { IsVisible: true } && Open().SequenceEqual(names), $"opening a playlist shows its songs in its order ({string.Join(",", Open())})");
        music.MoveInOpenList(2, 0);
        Check(Open().SequenceEqual(new[] { "Glass Harbour", "Neon Rain", "Static Bloom" }), $"songs in a playlist can be moved ({string.Join(",", Open())})");
        music.MoveInOpenList(0, 1);
        Check(Open()[1] == "Glass Harbour", $"one step down ({string.Join(",", Open())})");
        music.RemoveFromOpenList(new[] { songs[1] });
        Check(Open().SequenceEqual(new[] { "Neon Rain", "Glass Harbour" }) && music.Tracks.Contains(songs[1]), "and taken out, without leaving the library");
        Shot(window, "22h-playlist-open");
        string exported = Path.Combine(vault, "..", "smoke-mix-" + Environment.ProcessId + ".m3u8");
        lists.ExportTo(mix, exported);
        lists.Import(new[] { exported });
        Check(lists.Items.Any(i => i.Name == "Smoke mix 2" && i.Count == 2), "a playlist can be exported and imported");
        File.Delete(exported);
        music.Rate(new[] { songs[0] }, 5);
        var loved = lists.Items.First(i => i.Name == "Favourites");
        music.Open(loved);
        Check(Open().Contains("Neon Rain") && !Open().Contains("Static Bloom"), "a smart collection fills itself");
        music.ShowSongs = true;
        Check(music.Rows.OfType<TrackViewModel>().Count() == music.Tracks.Count, "the Songs tab is the whole library again");

        var editor = new CollectionEditor(loved.Smart!, false, c => c.Pick(music.Tracks, DateTime.UtcNow).Count);
        editor.AddRule();
        editor.Rules[1].Field = editor.Rules[1].Fields.First(f => f.Value == Services.RuleField.LastPlayed);
        var editing = new CollectionEditorWindow(editor) { Owner = window };
        editing.Show();
        await Settle(600);
        Check(editor.Build()?.Rules[1] == new Services.SmartRule(Services.RuleField.LastPlayed, Services.RuleOp.InLast, 30), "the rule editor builds rules");
        Shot(editing, "22i-smart-editor");
        editor.Rules[0].Value = "lots";
        Check(!editor.IsValid, "and doesn't accept nonsense");
        editing.Close();
        foreach (var made in lists.Items.Where(i => i.IsPlaylist).ToList()) lists.DeleteNow(made);

        Step("tag editor");
        string tagFolder = Path.Combine(Path.GetDirectoryName(vault) ?? vault, "bv-smoke-tags-" + Environment.ProcessId);
        try
        {
            Directory.CreateDirectory(tagFolder);
            var silence = Enumerable.Range(0, 200).SelectMany(_ => { var f = new byte[417]; f[0] = 0xFF; f[1] = 0xFB; f[2] = 0x90; f[3] = 0xC4; return f; }).ToArray();
            string one = Path.Combine(tagFolder, "one.mp3"), two = Path.Combine(tagFolder, "two.mp3");
            File.WriteAllBytes(one, silence);
            File.WriteAllBytes(two, silence);
            await music.AddFolderAsync(tagFolder);
            var tagged = music.Tracks.Where(t => t.Path.StartsWith(tagFolder)).ToList();
            var cover = new WriteableBitmap(1600, 1600, 96, 96, PixelFormats.Bgr24, null);
            var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(cover) } };
            using var pngBytes = new MemoryStream();
            png.Save(pngBytes);

            var many = new TagEditorViewModel(tagged.Select(t => t.Tags).ToList(), null, tagFolder);
            Check(!many.CanSave && many.Title.IsMixed && many.Title.Text == "", "the tag editor starts with nothing to save, and shows that values differ");
            many.Album.Text = "Smoke Signals";
            many.Artist.Text = "badsadtom";
            many.NumberInOrder = true;
            many.SetArt(pngBytes.ToArray());
            var tagWindow = new TagEditorWindow(many) { Owner = window };
            tagWindow.Show();
            await Settle(600);
            Check(many is { CanSave: true, Picture: BitmapSource { PixelWidth: 1200 } }, $"big artwork is made smaller ({many.Summary}; {many.PictureNote})");
            Shot(tagWindow, "22j-tag-editor");
            tagWindow.Close();

            await music.EditTagsAsync(tagged.Select((t, i) => (t.Path, many.EditFor(i))).ToList());
            Check(tagged.All(t => t.Album == "Smoke Signals" && t.Artist == "badsadtom") && tagged[0].Title == "one", "tags are written and the list shows them");
            using (var f = TagLib.File.Create(two)) Check(f.Tag.Track == 2 && f.Tag.Pictures.Length == 1 && f.Tag.Title is null, "the file has its number and artwork, and no title it was never given");
            Check(music.CanUndoTags && music.ScanText == "", "the change can be undone");
            await music.UndoTagsAsync();
            Check(File.ReadAllBytes(one).SequenceEqual(silence) && File.ReadAllBytes(two).SequenceEqual(silence), "undo gives back the very same files");
            Check(tagged.All(t => t.Album == "") && Directory.GetFiles(tagFolder).Length == 2, "and nothing else is left behind");

            Step("organizer");
            music.Rate([tagged[0]], 4);
            var movingMix = lists.Create("Moving movingMix", tagged);
            var organizer = new OrganizeViewModel(tagged.Select(t => new Services.SongToMove(t.Path, t.Tags, t.Date)).ToList(), [tagFolder], "{date:yyyy}/Song", true);
            await organizer.Planned;
            var organizeWindow = new OrganizeWindow(organizer) { Owner = window };
            organizeWindow.Show();
            await Settle(600);
            Check(organizer is { CanApply: true, Rows.Count: 2, ApplyText: "Move 2 songs" } && organizer.Rows[1].To.EndsWith("Song (2).mp3") && File.Exists(one), $"the organizer shows what would happen, and does nothing yet ({organizer.Summary})");
            Shot(organizeWindow, "22k-organizer");
            organizer.Pattern = "{artist}/{title}";
            await organizer.Planned;
            Check(!organizer.CanApply && organizer.Rows.All(r => r.Note == "It has no artist"), "songs without the tag stay where they are");
            organizer.Pattern = "{titel}";
            Check(!organizer.CanApply && organizer.Error.Contains("titel"), "a mistake in the pattern is explained");
            organizer.Pattern = "{date:yyyy}/Song";
            await organizer.Planned;
            organizeWindow.Close();

            await music.OrganizeAsync(organizer.Plan!);
            Check(tagged.All(t => File.Exists(t.Path) && t.Path.Contains("Song")) && !File.Exists(one) && music.Tracks.Contains(tagged[0]), "songs are moved and the list follows");
            Check(tagged[0].Rating == 4 && lists.SongsOf(movingMix).SequenceEqual(tagged) && music.CanUndoMoves, "with their stars and their place in a playlist");
            await music.Rescan();
            Check(music.Tracks.Contains(tagged[0]) && music.Tracks.Contains(tagged[1]) && tagged[0].Rating == 4, "a scan afterwards finds nothing new");
            await music.UndoMovesAsync();
            Check(File.ReadAllBytes(one).SequenceEqual(silence) && File.Exists(two) && Directory.GetFileSystemEntries(tagFolder).Length == 2 && !music.CanUndoMoves, "undo puts the files back and removes the folder it made");
            Check(tagged[0].Path == one && tagged[0].Rating == 4 && lists.SongsOf(movingMix).SequenceEqual(tagged), "and everything that refers to them");
            lists.DeleteNow(movingMix);

            Step("folders left alone");
            string game = Path.Combine(tagFolder, "A game"), voice = Path.Combine(game, "assets", "voice.mp3");
            Directory.CreateDirectory(Path.GetDirectoryName(voice)!);
            File.WriteAllBytes(voice, silence);
            await music.Rescan();
            var voiceTrack = music.Tracks.FirstOrDefault(t => t.Path == voice);
            Check(voiceTrack is not null && music.FoldersOf(voiceTrack).Select(f => (f.Name, f.Songs)).SequenceEqual([("A game", 1), (Path.Combine("A game", "assets"), 1)]), "a song's menu offers its folders");
            music.LeaveAlone(game);
            Check(!music.Tracks.Contains(voiceTrack!) && music.Tracks.Contains(tagged[0]), "a folder that is left alone disappears from the list at once");
            await music.Rescan();
            Check(music.Tracks.All(t => t.Path != voice) && File.Exists(voice), "a scan doesn't bring it back, and its files are still there");
            vm.Settings.MusicLeftAlone.Clear();
            music.LeftAloneChanged();
            await music.Rescan();
            Check(music.Tracks.Any(t => t.Path == voice), "and it can be music again");
        }
        finally
        {
            vm.Settings.MusicFolders.Clear();
            await music.Rescan();
            try { Directory.Delete(tagFolder, true); } catch { }
        }

        Step("equalizer");
        var sound = music.Sound;
        vm.OpenSoundSettingsCommand.Execute(null);
        await Settle(800);
        var popup = panel?.FindName("SoundPopup") as System.Windows.Controls.Primitives.Popup;
        Check(popup is { IsOpen: true }, "the sliders button opens the equalizer");
        sound.UsePreset(sound.Presets.First(p => p.Name == "Rock"));
        Check(sound.EqOn && sound.Bands[0].Gain == 4 && sound.Presets.Single(p => p.IsSelected).Name == "Rock", "a preset moves the sliders and turns the equalizer on");
        await Settle(400);
        Shot(window, "22c-equalizer");
        sound.Bands[0].Gain = 7;
        Check(!sound.Presets.Any(p => p.IsSelected), "moving a slider leaves the preset");
        sound.NewPresetName = "Smoke";
        sound.SavePreset();
        Check(vm.Settings.EqPresets.ContainsKey("Smoke") && sound.Presets.Single(p => p.IsSelected).Name == "Smoke", "your own preset is saved and selected");
        sound.DeletePreset(sound.Presets.First(p => p.Name == "Smoke"));
        Check(!vm.Settings.EqPresets.ContainsKey("Smoke"), "and can be deleted");
        sound.Levelling = Services.Audio.Levelling.Track;
        Check(sound.IsActive && vm.Settings.Levelling == "Track", "loudness levelling is remembered");
        sound.Levelling = Services.Audio.Levelling.Off;
        sound.UsePreset(sound.Presets[0]);
        sound.EqOn = false;
        Check(!sound.IsActive, "everything off again");
        if (popup?.Child is { } child && PresentationSource.FromVisual(child) is { } source)
            child.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, source, 0, System.Windows.Input.Key.Escape)
                { RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent });
        await Settle(400);
        Check(popup is { IsOpen: false } && !sound.IsOpen, "Esc closes the equalizer");

        vm.Layout.Show("Explorer");
        await Settle(400);
    }

    // ------------------------------------------------------------------ focus mode

    private static async Task FocusChecks(MainWindow window, MainViewModel vm, string vault)
    {
        Step("focus mode");
        var doc = vm.OpenFile(Path.Combine(vault, "Welcome.md"));
        if (doc is null) { Problems.Add("Focus: couldn't open Welcome.md"); return; }
        doc.ViewMode = ViewMode.Split;
        await Settle(800);
        doc.Host?.GoTo(14);
        var before = new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight);

        vm.IsFocusMode = true;
        await Settle(1200);
        Check(!window.TitleBar.IsVisible && !window.StatusBar.IsVisible, "Focus hides the title bar and status bar");
        Check(!window.Sidebar.IsVisible && !window.RightPanel.IsVisible && !window.ActivityBar.IsVisible, "Focus hides the side panels");
        Check(!window.MiniPlayerBar.IsVisible, "Focus hides the mini player");
        Check(window.ActualWidth >= SystemParameters.PrimaryScreenWidth - 2, $"Focus fills the screen ({window.ActualWidth:0} wide)");
        Check(doc.ViewMode == ViewMode.Split, "Focus leaves the tab's own view mode alone");
        Check(window.FocusBar.Opacity > 0.5, "the Focus bar shows for a moment on entry");
        Shot(window, "23-focus-bar");
        await Settle(4000);
        Check(window.FocusBar.Opacity < 0.1, "…and then fades so it's just the page");
        Shot(window, "24-focus-writing");

        vm.SetFocusGoalCommand.Execute("Words:20");
        int at = doc.Document.GetLineByNumber(Math.Min(14, doc.Document.LineCount)).EndOffset;
        doc.Document.Insert(at, " Twenty five brand new words appear here because the smoke test is writing a very small paragraph to reach its tiny goal today, hooray.");
        await Settle(3000);
        Check(vm.FocusProgress >= 1 && vm.FocusStatus.Contains("🎯"), $"a word goal fills up as you write ({vm.FocusStatus})");
        Shot(window, "25-focus-goal");
        doc.Document.UndoStack.Undo();

        vm.ToggleZenCommand.Execute(null); // F11 leaves Focus
        await Settle(1000);
        Check(!vm.IsFocusMode && window.TitleBar.IsVisible && window.StatusBar.IsVisible, "F11 leaves Focus and brings the chrome back");
        Check(Math.Abs(window.ActualWidth - before.Width) < 2 && Math.Abs(window.Left - before.Left) < 2, "the window goes back to its size");
        vm.SetFocusGoalCommand.Execute("None");
        vm.Settings.FocusSoundtrack = false;
    }

    // ------------------------------------------------------------------ write mode (WYSIWYG)

    private static async Task WriteChecks(MainWindow window, MainViewModel vm, string vault)
    {
        Step("write mode");
        var doc = vm.OpenFile(Path.Combine(vault, "Welcome.md"));
        if (doc is null) { Problems.Add("Write: couldn't open Welcome.md"); return; }
        doc.ViewMode = ViewMode.Split;
        await Settle(500);
        if (doc.IsDirty) doc.Save();
        string original = doc.Document.Text;

        doc.ViewMode = ViewMode.Write;
        var view = doc.Host as DocumentView;
        for (int i = 0; i < 40 && view is { IsWriteReady: false }; i++) await Settle(250);
        Check(view is { IsWriteReady: true }, "Write mode loads the note into the editor page");
        await Settle(800);
        Shot(window, "26-write");
        if (view is null) return;

        string? untouched = await view.WriteEvalAsync("bv.flush()");
        Check(untouched == "null" && doc.Document.Text == original && !doc.IsDirty, "opening a note in Write mode changes nothing");

        // Type at the start of the first block (the "Welcome to BadVault" heading).
        Check(await view.WriteEvalAsync("bv.select('Welcome')") == "true", "the heading can be selected");
        await view.WriteEvalAsync("bv.insertText('Smoke Welcome')");
        await view.FlushWriteAsync();
        int at = original.IndexOf("Welcome to BadVault", StringComparison.Ordinal);
        string expected = original.Insert(at, "Smoke ");
        Check(doc.Document.Text == expected, "typing in Write mode changes exactly that text in the Markdown");
        Check(doc.IsDirty, "…and marks the note unsaved");
        await Settle(600);
        Shot(window, "27-write-edited");

        // Ctrl+B goes to the page (bold), not to the window (toggle sidebar).
        bool sidebar = vm.IsSidebarVisible;
        Check(await view.WriteEvalAsync("bv.select('A vault is just a folder.')") == "true", "text can be selected in the page");
        view.WriteCommand("bold");
        await Settle(300);
        await view.FlushWriteAsync();
        Check(doc.Document.Text.Contains("**A vault is just a folder.**"), "the bold command wraps the selection in **");
        Check(vm.IsSidebarVisible == sidebar, "formatting in Write mode leaves the sidebar alone");

        // Undo in the source editor goes back, and the page follows.
        while (doc.Document.UndoStack.CanUndo && doc.Document.Text != original) doc.Document.UndoStack.Undo();
        Check(doc.Document.Text == original && !doc.IsDirty, "undo returns to the saved note");
        await Settle(800);
        string? reloaded = await view.WriteEvalAsync("document.querySelector('.bv-write h1')?.textContent ?? ''");
        Check(reloaded?.Contains("Welcome to BadVault") == true && reloaded?.Contains("Smoke") == false, $"the page follows changes made outside it ({reloaded})");

        await WriteUiChecks(window, view);
        await WriteFindAndFocusChecks(window, vm, doc, view);
        await view.FlushWriteAsync();
        while (doc.Document.UndoStack.CanUndo && doc.Document.Text != original) doc.Document.UndoStack.Undo();
        Check(doc.Document.Text == original, "undo removes everything the Write UI checks added");
        await Settle(500);

        doc.ViewMode = ViewMode.Split;
        await Settle(500);
        Check(doc.Document.Text == original, "leaving Write mode leaves the text alone");
    }

    /// <summary>The Write page's own UI: toolbar, / menu, selection bubble, table buttons, callouts.</summary>
    private static async Task WriteUiChecks(MainWindow window, DocumentView view)
    {
        Step("write mode UI");
        async Task<bool> Js(string script) => await view.WriteEvalAsync(script) == "true";

        Check(await Js("document.body.classList.contains('bv-has-toolbar') && !!document.querySelector('.bv-toolbar [data-cmd=bold]')"),
            "the formatting toolbar is shown");
        Check(await Js("getComputedStyle(document.querySelector('.bv-callout-title')).fontWeight >= 600 " +
                       "&& getComputedStyle(document.querySelector('.bv-callout-break')).display === 'block'"),
            "a callout's title is bold on its own line");

        // "/" at the end of a paragraph opens the block menu; Esc closes it.
        await view.WriteEvalAsync("bv.focus(); bv.select('locked in.')");
        await view.WriteEvalAsync("bv.insertText('locked in. /')");
        await Settle(400);
        Check(await Js("!!document.querySelector('.bv-suggest:not([hidden])')"), "typing / opens the block menu");
        Shot(window, "28-write-slash-menu");
        await view.WriteEvalAsync("document.querySelector('.bv-write').dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true }))");
        await Settle(200);
        Check(await Js("!document.querySelector('.bv-suggest:not([hidden])')"), "Esc closes the block menu");

        // Selecting text shows the formatting bubble.
        await view.WriteEvalAsync("bv.focus(); bv.select('A vault is just a folder.')");
        await Settle(400);
        Check(await Js("!!document.querySelector('.bv-bubble:not([hidden])')"), "selecting text shows the formatting bubble");
        Shot(window, "29-write-bubble");

        // In a table the toolbar swaps lists/blocks for the table's buttons; nothing floats over the text.
        await view.WriteEvalAsync("bv.focus(); bv.select('locked in.'); bv.command('table')");
        await Settle(500);
        Check(await Js("!document.querySelector('.bv-tb-group[data-kind=table]').hidden " +
                       "&& document.querySelector('.bv-tb-group[data-kind=notInTable]').hidden"),
            "in a table the toolbar shows the table buttons");
        Check(await Js("document.querySelector('.bv-tablebar').hidden"), "no floating table bar while the toolbar is on");
        Shot(window, "30-write-table-toolbar");
    }

    /// <summary>Phase 3: the page's find bar, and Focus mode staying in Write.</summary>
    private static async Task WriteFindAndFocusChecks(MainWindow window, MainViewModel vm, DocumentViewModel doc, DocumentView view)
    {
        Step("write mode find + focus");
        async Task<bool> Js(string script) => await view.WriteEvalAsync(script) == "true";
        const string typeVault = "(() => { const i = document.querySelector('.bv-find-input'); i.value = 'vault'; " +
                                 "i.dispatchEvent(new Event('input', { bubbles: true })); })()";

        view.ShowFind();
        await Settle(300);
        await view.WriteEvalAsync(typeVault);
        await Settle(300);
        Check(await Js("!document.querySelector('.bv-find').hidden && /^[0-9]+ of [0-9]+$/.test(document.querySelector('.bv-find-count').textContent)"),
            "Find in Write mode opens the page's find bar and counts the matches");
        Check(await Js("document.querySelectorAll('.bv-find-match').length > 1 && document.querySelectorAll('.bv-find-current').length === 1"),
            "…and highlights them, the current one brighter");
        Shot(window, "31-write-find");
        view.ShowFindReplace();
        await Settle(200);
        Check(await Js("!document.querySelector('.bv-find-replace').hidden"), "Find and Replace shows the replace row");

        // Focus mode keeps Write: column, no toolbar, dimming.
        vm.IsFocusMode = true;
        await Settle(1500);
        Check(doc.ViewMode == ViewMode.Write && view.IsWriteReady, "Focus mode stays in Write mode");
        Check(await Js("document.body.classList.contains('bv-focus') && getComputedStyle(document.querySelector('.bv-toolbar')).display === 'none'"),
            "Focus in Write hides the toolbar");
        await view.WriteEvalAsync("bv.select('A vault is just a folder.')");
        await Settle(300);
        Check(await Js("document.querySelectorAll('.bv-write .bv-dim').length > 0"), "Focus in Write dims all but the current paragraph");
        Shot(window, "32-write-focus");

        // Esc: first closes what the page has open, then leaves Focus.
        await view.WriteEscapeInFocusAsync();
        Check(vm.IsFocusMode && await Js("document.querySelector('.bv-find').hidden"), "Esc in Focus closes the find bar first");
        await view.WriteEscapeInFocusAsync();
        Check(!vm.IsFocusMode, "…and the next Esc leaves Focus");
        await Settle(800);
        Check(await Js("!document.body.classList.contains('bv-focus') && document.querySelectorAll('.bv-dim').length === 0"),
            "leaving Focus brings the page back to normal");
    }

    // ------------------------------------------------------------------ themes

    private static async Task ThemeChecks(MainWindow window, MainViewModel vm, string vault)
    {
        // Markdown in split view (UI + editor syntax + preview) with the explorer open, in every theme.
        vm.Layout.Show("Explorer");
        vm.Layout.Show("Outline");
        var md = vm.OpenFile(Path.Combine(vault, "Welcome.md"));
        if (md is not null) md.ViewMode = ViewMode.Split;
        string original = vm.Settings.Theme;
        foreach (var theme in Services.ThemeService.All.ToList())
        {
            vm.SetTheme(theme.Name);
            Check(Services.ThemeService.Current.Name == theme.Name, $"theme \"{theme.Name}\" applies");
            await Settle(1800);
            Shot(window, "theme-" + Slug(theme.Name) + "-markdown");
            vm.OpenFile(Path.Combine(vault, "Scripts", "DoorTrigger.luau"));
            await Settle(700);
            Shot(window, "theme-" + Slug(theme.Name) + "-code");
            if (md is not null) vm.ActiveDocument = md;
        }

        // Accent override follows through, then back to normal.
        vm.Settings.AccentOverride = "#2DD4BF";
        vm.SetTheme("Daylight");
        Check(Services.ThemeService.Current["Accent"] != Services.Rgba.Parse("#A78BFA"), "accent override applies");
        await Settle(1500);
        Shot(window, "theme-daylight-teal-accent");
        vm.Settings.AccentOverride = null;
        vm.SetTheme(original);

        // The settings window, appearance section.
        var settings = new SettingsWindow(vm.Settings) { Owner = window };
        settings.Show();
        await Settle(1000);
        Shot(settings, "18-settings-appearance");
        var rows = () => settings.Pages.Children.OfType<System.Windows.Controls.StackPanel>()
            .SelectMany(p => p.Children.OfType<System.Windows.Controls.Border>())
            .SelectMany(b => ((System.Windows.Controls.StackPanel)b.Child).Children.OfType<Controls.SettingRow>())
            .Where(r => r.IsVisible).Select(r => r.Header).ToList();
        settings.Search.Text = "tab size";
        await Settle(200);
        Check(rows() is ["Tab size"], $"searching the settings finds one in another section ({string.Join(", ", rows())})");
        settings.Search.Text = "";
        settings.Sections.SelectedIndex = 3;
        await Settle(200);
        Check(rows().Contains("Open notes in") && !rows().Contains("Tab size"), "a section shows only its own settings");
        Shot(settings, "18b-settings-notes");
        settings.Sections.SelectedIndex = 4;
        await Settle(200);
        Check(rows() is ["Folders to leave alone"], "the Music section is there");
        Shot(settings, "18c-settings-music");
        settings.Close();
        await Settle(300);

        // The Theme Browser, with one favourite starred; closing it must put the theme back.
        string before = Services.ThemeService.Current.Name;
        var browser = new ThemeBrowserWindow(vm.Settings.Theme, vm.Settings.AccentOverride, ["Ember"]) { Owner = window };
        browser.Show();
        await Settle(1200);
        Check(browser.FindName("List") is System.Windows.Controls.ListBox { Items.Count: > 0 } list
              && ((dynamic)list.Items[0]).Name == "Ember", "theme browser lists favourites first");
        Shot(browser, "19-theme-browser");
        browser.Close();
        await Settle(300);
        Check(Services.ThemeService.Current.Name == before, "closing the theme browser keeps the theme");
    }

    private static string Slug(string s) => new(s.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray());

    private static string CopyVault(string source)
    {
        source = Path.GetFullPath(source);
        string target = Path.Combine(Path.GetTempPath(), "badvault-smoke-" + Guid.NewGuid().ToString("N")[..8], Path.GetFileName(source));
        foreach (var dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, dir)));
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(target, Path.GetRelativePath(source, file)));
        return target;
    }

    private static async Task Settle(int ms)
    {
        Step($"settle {ms}ms after \"{_step}\"");
        await Task.Delay(ms);
        // Let pending layout and render work run before we look at the window.
        await Application.Current.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private static void Shot(Window window, string name)
    {
        Step("screenshot " + name);
        // 1) What is really on screen, WebView2 included. Needs an interactive desktop, which CI runners have.
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (GetWindowRect(hwnd, out var r) && r.Right > r.Left && r.Bottom > r.Top)
                Save(CaptureScreen(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), $"{name}.png");
        }
        catch (Exception ex) { lock (Notes) Notes.Add($"screen capture failed for {name}: {ex.Message}"); }

        // 2) WPF's own render of the window: always works, but cannot see inside WebView2.
        try
        {
            var dpi = VisualTreeHelper.GetDpi(window);
            var root = (FrameworkElement)window.Content;
            var bmp = new RenderTargetBitmap(
                (int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY),
                dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            // Paint the window background first; transparent areas otherwise show up as white in viewers.
            var bg = new DrawingVisual();
            using (var dc = bg.RenderOpen())
                dc.DrawRectangle((Brush)Application.Current.Resources["Bg0"], null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            bmp.Render(bg);
            bmp.Render(root);
            Save(bmp, Path.Combine("wpf", $"{name}.png"));
        }
        catch (Exception ex) { lock (Notes) Notes.Add($"wpf render failed for {name}: {ex.Message}"); }
    }

    private static void Save(BitmapSource bmp, string relative)
    {
        string path = Path.Combine(_outDir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private static void WriteReport(int exitCode)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"BadVault smoke test: {(exitCode == 0 ? "PASS" : "FAIL")}");
        sb.AppendLine($"Problems: {Problems.Count}");
        foreach (var p in Problems) sb.AppendLine("  - " + p.Replace("\n", "\n    "));
        sb.AppendLine();
        sb.AppendLine("Notes:");
        foreach (var n in Notes) sb.AppendLine("  - " + n);
        try { File.WriteAllText(Path.Combine(_outDir, "report.txt"), sb.ToString()); } catch { }
        try
        {
            string log = Path.Combine(Services.AppSettings.AppDataDir, "errors.log");
            if (File.Exists(log)) File.Copy(log, Path.Combine(_outDir, "errors.log"), overwrite: true);
        }
        catch { }
        Console.WriteLine(sb.ToString());
    }

    /// <summary>Turns WPF's binding trace ("System.Windows.Data Error: 40 : ...") into smoke-test problems.</summary>
    private sealed class BindingErrorListener : TraceListener
    {
        private readonly StringBuilder _line = new();
        public override void Write(string? message) => _line.Append(message);
        public override void WriteLine(string? message)
        {
            _line.Append(message);
            string text = _line.ToString();
            _line.Clear();
            lock (Problems) Problems.Add("Binding: " + text);
        }
    }

    // ---- screen capture via GDI ----------------------------------------

    private static BitmapSource CaptureScreen(int x, int y, int w, int h)
    {
        IntPtr screen = GetDC(IntPtr.Zero);
        IntPtr mem = CreateCompatibleDC(screen);
        IntPtr hbmp = CreateCompatibleBitmap(screen, w, h);
        IntPtr old = SelectObject(mem, hbmp);
        try
        {
            BitBlt(mem, 0, 0, w, h, screen, x, y, 0x00CC0020 /* SRCCOPY */);
            SelectObject(mem, old);
            var src = Imaging.CreateBitmapSourceFromHBitmap(hbmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();
            return src;
        }
        finally
        {
            DeleteObject(hbmp);
            DeleteDC(mem);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int w, int h);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
}
