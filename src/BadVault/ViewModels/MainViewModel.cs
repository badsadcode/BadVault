using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using BadVault.Services;
using BadVault.Views;
using Microsoft.Win32;

namespace BadVault.ViewModels;

/// <summary>
/// The app's brain: the vault, the file tree, open tabs, side panels, search, tags and the command list.
/// Views bind to this; dialogs are shown through <see cref="Dialogs"/>.
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    public AppSettings Settings { get; }
    public VaultService Vault { get; } = new();
    public MarkdownRenderer Renderer { get; }
    public MusicViewModel Music { get; }
    public VideoViewModel Video { get; }
    public Toast Toast { get; } = new();

    /// <summary>Local history: earlier versions of files (File → History).</summary>
    public SnapshotStore Snapshots { get; } = new(Path.Combine(AppSettings.AppDataDir, "history"));

    /// <summary>Crash recovery: unsaved text of open documents.</summary>
    public DraftStore Drafts { get; } = new(Path.Combine(AppSettings.AppDataDir, "drafts"));

    public ObservableCollection<FileNodeViewModel> RootNodes { get; } = new();
    public ObservableCollection<DocumentViewModel> Documents { get; } = new();
    public ObservableCollection<string> RecentVaults { get; } = new();
    public ObservableCollection<SearchFileGroup> SearchResults { get; } = new();
    public ObservableCollection<TagItem> Tags { get; } = new();
    public ObservableCollection<NoteLink> TaggedNotes { get; } = new();
    public ObservableCollection<NoteLink> Backlinks { get; } = new();
    public ObservableCollection<NoteLink> OutgoingLinks { get; } = new();
    public List<PaletteCommand> Commands { get; } = new();

    [ObservableProperty] private DocumentViewModel? _activeDocument;
    [ObservableProperty] private bool _isZenMode;
    [ObservableProperty] private string _searchQuery = "";
    [ObservableProperty] private bool _searchMatchCase;
    [ObservableProperty] private bool _searchRegex;
    [ObservableProperty] private string _searchSummary = "";
    [ObservableProperty] private bool _isSearching;
    [ObservableProperty] private TagItem? _selectedTag;
    [ObservableProperty] private FileNodeViewModel? _selectedNode;
    [ObservableProperty] private bool _isLoadingVault;
    /// <summary>The media keys and Windows' overlay are the video's (it played last), not the music's.</summary>
    [ObservableProperty] private bool _videoHasMediaKeys;

    private readonly DispatcherTimer _toastTimer;
    private readonly DispatcherTimer _searchDebounce;
    private CancellationTokenSource? _searchCts;

    public MainViewModel(AppSettings settings)
    {
        Settings = settings;
        Renderer = new MarkdownRenderer(Vault);
        Music = new MusicViewModel(settings);
        Music.Notify += ShowToast;
        Music.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MusicViewModel.HasCurrentTrack)) NotifyMiniPlayer(); };
        Video = new VideoViewModel(settings);
        Video.Notify += ShowToast;
        Video.ShowRequested += ShowVideoPanel;
        Video.LinkRequested += LinkMoment;
        Video.PictureRequested += () => _ = PictureMoment();
        // Music and video never play over each other: the one that starts pauses the other.
        // The one that played last has the media keys.
        Music.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(MusicViewModel.IsPlaying) || !Music.IsPlaying) return;
            Video.Pause();
            VideoHasMediaKeys = false;
        };
        Video.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(VideoViewModel.IsPlaying) && Video.IsPlaying) { Music.Pause(); VideoHasMediaKeys = true; }
            if (e.PropertyName == nameof(VideoViewModel.HasVideo) && !Video.HasVideo) VideoHasMediaKeys = false;
        };
        ApplyHistorySettings();
        ThemeService.Changed += OnThemeChanged;

        Layout = PanelLayout.FromState(settings.Panels
            ?? PanelLayout.Migrate(settings.ActivePanel, settings.SidebarVisible, settings.RightPanelVisible, null));
        PanelTabs = PanelLayout.AllPanels.ToDictionary(id => id, MakePanelTab);
        Layout.Changed += OnLayoutChanged;
        Backlinks.CollectionChanged += (_, _) => PanelTabs["Links"].Badge = Backlinks.Count;
        RebuildPanelTabs();
        foreach (var v in settings.RecentVaults) RecentVaults.Add(v);

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); Toast.IsVisible = false; };

        _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _searchDebounce.Tick += async (_, _) => { _searchDebounce.Stop(); await RunSearchAsync(); };

        Vault.FilesChanged += OnVaultFilesChanged;
        RegisterCommands();
    }

    // ================================================================== derived state

    public bool HasVault => Vault.IsOpen;
    public string VaultName => Vault.IsOpen ? Vault.Name : "No vault";
    public bool HasDocuments => Documents.Count > 0;
    public string WindowTitle => ActiveDocument is null ? $"BadVault — {VaultName}" : $"{ActiveDocument.Title} — {VaultName}";

    partial void OnActiveDocumentChanged(DocumentViewModel? oldValue, DocumentViewModel? newValue)
    {
        if (oldValue is not null) oldValue.IsActive = false;
        if (newValue is not null)
        {
            newValue.IsActive = true;
            AppSettings.PushRecent(Settings.RecentFiles, newValue.FilePath, 30);
            RevealInTree(newValue.FilePath, expand: false);
        }
        OnPropertyChanged(nameof(WindowTitle));
        RefreshLinks();
    }

    // ================================================================== docked panels

    /// <summary>Which panel sits where. The main window moves the controls; this just keeps the facts.</summary>
    public PanelLayout Layout { get; }
    public IReadOnlyDictionary<string, PanelTab> PanelTabs { get; }
    public ObservableCollection<PanelTab> LeftPanels { get; } = new();
    public ObservableCollection<PanelTab> RightPanels { get; } = new();

    public bool HasLeftPanels => LeftPanels.Count > 0;
    public bool HasRightPanels => RightPanels.Count > 0;

    /// <summary>View menu checkboxes. "Sidebar" is the left side, the right panel is the right side.</summary>
    public bool IsSidebarVisible
    {
        get => Layout.IsOpen(DockSide.Left);
        set => Layout.SetSideOpen(DockSide.Left, value);
    }

    public bool IsRightPanelVisible
    {
        get => Layout.IsOpen(DockSide.Right);
        set => Layout.SetSideOpen(DockSide.Right, value);
    }

    private static PanelTab MakePanelTab(string id) => id switch
    {
        "Explorer" => new PanelTab { Id = id, Title = "Explorer", Glyph = Icons.Explorer, Shortcut = "Ctrl+Shift+E" },
        "Search" => new PanelTab { Id = id, Title = "Search", Glyph = Icons.Search, Shortcut = "Ctrl+Shift+F" },
        "Tags" => new PanelTab { Id = id, Title = "Tags", Glyph = Icons.Tag },
        "Music" => new PanelTab { Id = id, Title = "Music", Glyph = Icons.Music, Shortcut = "Ctrl+Shift+M" },
        "Video" => new PanelTab { Id = id, Title = "Video", Glyph = Icons.Video },
        "Sketch" => new PanelTab { Id = id, Title = "Sketchpad", Glyph = Icons.Scratchpad },
        "Outline" => new PanelTab { Id = id, Title = "Outline", Glyph = Icons.Outline },
        "Links" => new PanelTab { Id = id, Title = "Links", Glyph = Icons.WebLink },
        _ => new PanelTab { Id = id, Title = id, Glyph = Icons.File },
    };

    private void OnLayoutChanged()
    {
        Settings.Panels = Layout.ToState();
        RebuildPanelTabs();
        OnPropertyChanged(nameof(IsSidebarVisible));
        OnPropertyChanged(nameof(IsRightPanelVisible));
        if (Layout.IsVisible("Tags")) RefreshTags();
    }

    private void RebuildPanelTabs()
    {
        Sync(LeftPanels, DockSide.Left);
        Sync(RightPanels, DockSide.Right);
        foreach (var tab in PanelTabs.Values) tab.IsActive = Layout.IsVisible(tab.Id) && Layout.SideOf(tab.Id) != DockSide.Floating;
        OnPropertyChanged(nameof(HasLeftPanels));
        OnPropertyChanged(nameof(HasRightPanels));

        void Sync(ObservableCollection<PanelTab> list, DockSide side)
        {
            var want = Layout.PanelsOn(side).Select(id => PanelTabs[id]).ToList();
            if (want.SequenceEqual(list)) return;
            list.Clear();
            foreach (var t in want) list.Add(t);
        }
    }

    /// <summary>Dock a panel on the left or right, or pop it out into its own window.</summary>
    public void MovePanel(string panel, DockSide side)
    {
        Layout.Move(panel, side);
        string where = side switch { DockSide.Left => "the left", DockSide.Right => "the right", _ => "its own window" };
        ShowToast($"{PanelTabs[panel].Title} moved to {where}");
    }

    partial void OnSearchQueryChanged(string value) { _searchDebounce.Stop(); _searchDebounce.Start(); }
    partial void OnSearchMatchCaseChanged(bool value) { _searchDebounce.Stop(); _searchDebounce.Start(); }
    partial void OnSearchRegexChanged(bool value) { _searchDebounce.Stop(); _searchDebounce.Start(); }

    partial void OnSelectedTagChanged(TagItem? value)
    {
        TaggedNotes.Clear();
        if (value is null) return;
        foreach (var n in Vault.NotesWithTag(value.Name))
            TaggedNotes.Add(new NoteLink { Path = n.Path, Context = Vault.RelativePath(n.Path) });
    }

    // ================================================================== toast

    public void ShowToast(string message)
    {
        Toast.Message = message;
        Toast.IsVisible = true;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    // ================================================================== vault

    [RelayCommand]
    private async Task OpenVault()
    {
        var dlg = new OpenFolderDialog { Title = "Open a folder as your vault" };
        if (dlg.ShowDialog() == true) await OpenVaultAsync(dlg.FolderName);
    }

    [RelayCommand]
    private async Task OpenRecentVault(string path) => await OpenVaultAsync(path);

    public async Task OpenVaultAsync(string path)
    {
        if (!Directory.Exists(path))
        {
            ShowToast($"Folder not found: {path}");
            Settings.RecentVaults.Remove(path);
            RecentVaults.Remove(path);
            return;
        }
        if (!await CloseAllDocumentsAsync()) return;

        IsLoadingVault = true;
        try
        {
            await Vault.OpenAsync(path);
        }
        finally
        {
            IsLoadingVault = false;
        }
        Settings.LastVault = Vault.RootPath;
        AppSettings.PushRecent(Settings.RecentVaults, Vault.RootPath!);
        RecentVaults.Clear();
        foreach (var v in Settings.RecentVaults) RecentVaults.Add(v);

        RebuildTree();
        RefreshTags();
        SearchResults.Clear();
        OnPropertyChanged(nameof(HasVault));
        OnPropertyChanged(nameof(VaultName));
        OnPropertyChanged(nameof(WindowTitle));
        ShowToast($"📚 Opened vault \"{Vault.Name}\" ({Vault.Notes.Count()} notes)");
    }

    /// <summary>Startup: reopen the last vault and the tabs that were open.</summary>
    public async Task RestoreSessionAsync()
    {
        Video.RestoreLast();
        if (Settings.LastVault is { } last && Directory.Exists(last))
        {
            await OpenVaultAsync(last);
            if (Settings.RestoreSession)
            {
                foreach (var f in Settings.OpenFiles.Where(File.Exists).ToList()) OpenFile(f, activate: false);
                var active = Documents.FirstOrDefault(d => d.FilePath.Equals(Settings.ActiveFile, StringComparison.OrdinalIgnoreCase));
                ActiveDocument = active ?? Documents.FirstOrDefault();
            }
        }
    }

    /// <summary>Saves layout/session into settings. Called on exit.</summary>
    public void CaptureSession()
    {
        Settings.OpenFiles = Documents.Select(d => d.FilePath).ToList();
        Settings.ActiveFile = ActiveDocument?.FilePath;
    }

    private void OnVaultFilesChanged(IReadOnlyCollection<string> changed)
    {
        // Saving a file fires the watcher too. Only rebuild the tree when something was
        // created, deleted or renamed, otherwise autosave would make the tree flicker while typing.
        var known = new HashSet<string>(AllNodes(RootNodes).Select(n => n.FullPath), StringComparer.OrdinalIgnoreCase);
        bool structural = changed.Any(p =>
        {
            if (Path.GetFileName(p).StartsWith('.')) return false;
            bool exists = File.Exists(p) || Directory.Exists(p);
            return exists != known.Contains(p);
        });
        if (structural) RebuildTree();
        if (changed.Any(LanguageService.IsImage)) foreach (var d in Documents) d.Host?.RefreshPictures();

        foreach (var doc in Documents.ToList())
        {
            if (!changed.Any(c => doc.FilePath.StartsWith(c, StringComparison.OrdinalIgnoreCase))) continue;
            if (!File.Exists(doc.FilePath))
            {
                if (!doc.IsDirty) CloseDocumentNow(doc);
                else ShowToast($"⚠ {doc.FileName} was deleted on disk. Save to recreate it.");
            }
            else doc.ReloadIfChangedOnDisk();
        }
        RefreshLinks();
        if (Layout.IsVisible("Tags")) RefreshTags();
    }

    public void OnNoteSaved(string path, string text)
    {
        if (!Vault.IsOpen || !path.StartsWith(Vault.RootPath!, StringComparison.OrdinalIgnoreCase)) return;
        Vault.UpdateNote(path, text);
        RefreshLinks();
    }

    // ================================================================== tree

    public void RebuildTree()
    {
        if (Vault.RootPath is null) { RootNodes.Clear(); return; }

        var expanded = new HashSet<string>(AllNodes(RootNodes).Where(n => n.IsExpanded).Select(n => n.FullPath), StringComparer.OrdinalIgnoreCase);
        string? selected = SelectedNode?.FullPath;

        RootNodes.Clear();
        foreach (var node in BuildChildren(Vault.RootPath, expanded)) RootNodes.Add(node);

        if (selected is not null)
        {
            var again = AllNodes(RootNodes).FirstOrDefault(n => n.FullPath.Equals(selected, StringComparison.OrdinalIgnoreCase));
            if (again is not null) again.IsSelected = true;
        }
    }

    private static IEnumerable<FileNodeViewModel> BuildChildren(string dir, HashSet<string> expanded)
    {
        string[] dirs, files;
        try
        {
            dirs = Directory.GetDirectories(dir);
            files = Directory.GetFiles(dir);
        }
        catch { yield break; }

        foreach (var d in dirs.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(d);
            if (VaultService.IgnoredFolders.Contains(name) || name.StartsWith('.')) continue;
            var node = new FileNodeViewModel(d, true) { IsExpanded = expanded.Contains(d) };
            foreach (var c in BuildChildren(d, expanded)) node.Children.Add(c);
            yield return node;
        }
        foreach (var f in files.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            if (Path.GetFileName(f).StartsWith('.')) continue;
            yield return new FileNodeViewModel(f, false);
        }
    }

    public static IEnumerable<FileNodeViewModel> AllNodes(IEnumerable<FileNodeViewModel> nodes)
    {
        foreach (var n in nodes)
        {
            yield return n;
            foreach (var c in AllNodes(n.Children)) yield return c;
        }
    }

    private void RevealInTree(string path, bool expand)
    {
        FileNodeViewModel? found = null;
        void Walk(IEnumerable<FileNodeViewModel> nodes, List<FileNodeViewModel> trail)
        {
            foreach (var n in nodes)
            {
                if (found is not null) return;
                if (n.FullPath.Equals(path, StringComparison.OrdinalIgnoreCase))
                {
                    found = n;
                    if (expand) foreach (var t in trail) t.IsExpanded = true;
                    return;
                }
                if (n.IsDirectory && path.StartsWith(n.FullPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    trail.Add(n);
                    Walk(n.Children, trail);
                    trail.RemoveAt(trail.Count - 1);
                }
            }
        }
        Walk(RootNodes, new List<FileNodeViewModel>());
        if (found is not null && (expand || found.IsSelected == false)) found.IsSelected = true;
    }

    /// <summary>The folder new files go into: selected folder, else the active file's folder, else the vault root.</summary>
    private string TargetFolder(FileNodeViewModel? node = null)
    {
        node ??= SelectedNode;
        if (node is not null) return node.IsDirectory ? node.FullPath : Path.GetDirectoryName(node.FullPath)!;
        if (ActiveDocument is not null && Vault.RootPath is not null && ActiveDocument.FilePath.StartsWith(Vault.RootPath, StringComparison.OrdinalIgnoreCase))
            return Path.GetDirectoryName(ActiveDocument.FilePath)!;
        return Vault.RootPath ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    }

    // ================================================================== opening files

    [RelayCommand]
    private void OpenNode(FileNodeViewModel? node)
    {
        if (node is null) return;
        if (node.IsDirectory) { node.IsExpanded = !node.IsExpanded; return; }
        OpenFile(node.FullPath);
    }

    [RelayCommand]
    private void OpenFileDialog()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Open file",
            Multiselect = true,
            InitialDirectory = Vault.RootPath ?? "",
            Filter = "Supported files|*.md;*.markdown;*.cs;*.lua;*.luau;*.html;*.htm;*.css;*.js;*.json;*.xml;*.txt|" + VideoViewModel.DialogFilter + "|All files|*.*",
        };
        if (dlg.ShowDialog() == true)
            foreach (var f in dlg.FileNames) OpenFile(f);
    }

    /// <summary>Opens anything: text files in a tab, audio in the music player, video in its panel, the rest with Windows.</summary>
    public DocumentViewModel? OpenFile(string path, bool activate = true)
    {
        var existing = Documents.FirstOrDefault(d => d.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            if (activate) ActiveDocument = existing;
            return existing;
        }

        string ext = Path.GetExtension(path);
        if (MusicViewModel.AudioExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
        {
            Music.AddTracks(new[] { path });
            Music.PlayTrack(Music.Tracks.FirstOrDefault(t => t.Path.Equals(path, StringComparison.OrdinalIgnoreCase)));
            return null;
        }

        if (Services.Video.VideoFormats.IsVideo(path))
        {
            Video.Open(path);
            return null;
        }

        if (!LanguageService.IsTextFile(path) || LanguageService.IsImage(path))
        {
            // Our own sketches open for drawing on; other pictures in Windows' viewer.
            if (Services.Sketch.SketchSource.IsSketchFile(path)) { Sketchpad.OpenFile(this, path); return null; }
            ShellOpen(path);
            return null;
        }

        try
        {
            var doc = new DocumentViewModel(this, path);
            int insertAt = ActiveDocument is null ? Documents.Count : Documents.IndexOf(ActiveDocument) + 1;
            Documents.Insert(insertAt, doc);
            OnPropertyChanged(nameof(HasDocuments));
            OnPropertyChanged(nameof(ShowTabStrip));
            if (activate) ActiveDocument = doc;
            return doc;
        }
        catch (Exception ex)
        {
            ShowToast($"⚠ Couldn't open {Path.GetFileName(path)}: {ex.Message}");
            return null;
        }
    }

    public void OpenAndGoTo(string path, int line, int column = 1, int length = 0)
    {
        var doc = OpenFile(path);
        if (doc is null) return;
        // The view may not exist yet for a brand new tab: wait until it has loaded.
        Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => doc.Host?.GoTo(line, column, length));
    }

    /// <summary>Follows a [[wiki link]]. Creates the note if it doesn't exist yet (Obsidian-style).</summary>
    public void OpenNoteLink(string target, string? heading = null)
    {
        string? path = Vault.ResolveLink(target);
        if (Services.Video.VideoFormats.IsVideo(target))
        {
            // [[talk.mp4#t=754]], the way Obsidian writes it. Never a new note called "talk.mp4".
            if (path is null) ShowToast($"Not found: {target}");
            else OpenVideoAt(path, Services.Video.TimeLink.Seconds(heading));
            return;
        }
        if (path is null)
        {
            if (!Vault.IsOpen) return;
            string folder = ActiveDocument is not null ? Path.GetDirectoryName(ActiveDocument.FilePath)! : Vault.RootPath!;
            path = CreateNoteFile(folder, target);
            if (path is null) return;
            ShowToast($"✨ Created note \"{target}\"");
        }
        var doc = OpenFile(path);
        if (doc is not null && heading is not null)
            Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                var item = doc.Outline.FirstOrDefault(o => o.Title.Equals(heading, StringComparison.OrdinalIgnoreCase));
                if (item is not null) doc.Host?.GoTo(item.Line);
            });
    }

    /// <summary>A link to a video, maybe to a moment in it.</summary>
    public void OpenVideoAt(string path, double? seconds)
    {
        if (!File.Exists(path)) { ShowToast($"Not found: {Path.GetFileName(path)}"); return; }
        if (seconds is { } at) Video.OpenAt(path, at);
        else Video.Open(path);
    }

    /// <summary>The note a time link or picture goes into: the one in front, at its caret.</summary>
    private DocumentViewModel? NoteForVideo()
    {
        if (!Video.AreControlsShown) { ShowToast("Open a video first"); return null; }
        if (ActiveDocument is { IsMarkdown: true, Host: not null } note) return note;
        Video.Flash("Open a note first: it goes where the cursor is", 2.5);
        ShowToast("Open a note first: the video's links and pictures go where the cursor is");
        return null;
    }

    /// <summary>[12:34](talk.mp4#t=754) into the note: a link that opens the video right here.</summary>
    [RelayCommand]
    private void LinkMoment()
    {
        if (NoteForVideo() is not { } note) return;
        double at = Math.Floor(Video.CurrentSeconds);
        string time = VideoViewModel.Time(at);
        note.Host!.InsertTimeLink(time, Services.Video.TimeLink.Href(Video.FilePath!, note.FilePath, Vault.RootPath, at));
        Video.Flash($"{time} linked in {note.Title}", 1.8);
    }

    /// <summary>What the video shows right now, saved with the attachments and put into the note.</summary>
    [RelayCommand]
    private async Task PictureMoment()
    {
        if (NoteForVideo() is not { } note) return;
        if (Vault.RootPath is not { } root) { ShowToast("⚠ Open a vault first: pictures are stored inside it"); return; }
        string name = Services.Video.TimeLink.PictureName(Video.FilePath!, VideoViewModel.Time(Math.Floor(Video.CurrentSeconds)));
        if (Video.Grab() is not { } picture) { Video.Flash("There's no picture to take"); return; }
        try
        {
            string folder = Path.Combine(root, Settings.AttachmentsFolder);
            // Packing a 4K picture takes a moment: not on the UI thread, or the video would stutter.
            string file = await Task.Run(() =>
            {
                Directory.CreateDirectory(folder);
                string path = ImageImport.UniquePath(folder, name);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(picture));
                using var stream = File.Create(path);
                encoder.Save(stream);
                return path;
            });
            if (!Documents.Contains(note) || note.Host is null) { ShowToast($"🖼 Saved {Path.GetFileName(file)}, but the note is closed"); return; }
            note.Host.InsertPicture($"![[{Path.GetFileName(file)}]]");
            Video.Flash($"Picture in {note.Title}", 1.8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            ShowToast($"⚠ Couldn't save the picture: {ex.Message}");
        }
    }

    /// <summary>The Sketchpad, for the note in front: what's drawn goes there at its cursor.</summary>
    [RelayCommand]
    private void InsertSketch() => Sketchpad.Open(this);

    /// <summary>The Explorer's "Draw on it": a sketch to change, or a picture to draw on (a copy is saved next to it).</summary>
    [RelayCommand]
    private void DrawOn(FileNodeViewModel? node)
    {
        if ((node ?? SelectedNode) is { IsPicture: true } picture) Sketchpad.OpenFile(this, picture.FullPath);
    }

    [RelayCommand]
    private void OpenNoteLinkItem(NoteLink? link)
    {
        if (link is not null) OpenFile(link.Path);
    }

    public void OpenTag(string tag)
    {
        RefreshTags();
        Layout.Show("Tags");
        SelectedTag = Tags.FirstOrDefault(t => t.Name.Equals(tag, StringComparison.OrdinalIgnoreCase));
    }

    public static void ShellOpen(string pathOrUrl)
    {
        try { Process.Start(new ProcessStartInfo(pathOrUrl) { UseShellExecute = true }); }
        catch { /* nothing sensible to do */ }
    }

    // ================================================================== creating things

    [RelayCommand]
    private void NewNote(FileNodeViewModel? node)
    {
        if (!EnsureVault()) return;
        string? name = Dialogs.Prompt("New note", "Name your note", "Untitled");
        if (string.IsNullOrWhiteSpace(name)) return;
        string? path = CreateNoteFile(TargetFolder(node), name);
        if (path is not null) OpenFile(path);
    }

    [RelayCommand]
    private void NewFile(FileNodeViewModel? node)
    {
        if (!EnsureVault()) return;
        string? name = Dialogs.Prompt("New file", "File name with extension (e.g. script.lua, Player.cs, index.html)", "script.lua");
        if (string.IsNullOrWhiteSpace(name)) return;
        string path = Path.Combine(TargetFolder(node), name.Trim());
        if (File.Exists(path)) { OpenFile(path); return; }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            AtomicFile.WriteAllText(path, StarterContent(path));
            RebuildTree();
            OpenFile(path);
        }
        catch (Exception ex) { ShowToast($"⚠ {ex.Message}"); }
    }

    [RelayCommand]
    private void NewFolder(FileNodeViewModel? node)
    {
        if (!EnsureVault()) return;
        string? name = Dialogs.Prompt("New folder", "Folder name", "New folder");
        if (string.IsNullOrWhiteSpace(name)) return;
        try
        {
            string path = Path.Combine(TargetFolder(node), name.Trim());
            Directory.CreateDirectory(path);
            RebuildTree();
            RevealInTree(path, expand: true);
        }
        catch (Exception ex) { ShowToast($"⚠ {ex.Message}"); }
    }

    private string? CreateNoteFile(string folder, string name)
    {
        name = string.Concat(name.Trim().Split(Path.GetInvalidFileNameChars()));
        if (name.Length == 0) return null;
        string path = Path.Combine(folder, name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? name : name + ".md");
        int i = 2;
        while (File.Exists(path)) path = Path.Combine(folder, $"{name} {i++}.md");
        try
        {
            Directory.CreateDirectory(folder);
            string content = $"# {Path.GetFileNameWithoutExtension(path)}\n\n";
            AtomicFile.WriteAllText(path, content);
            Vault.UpdateNote(path, content);
            RebuildTree();
            return path;
        }
        catch (Exception ex)
        {
            ShowToast($"⚠ {ex.Message}");
            return null;
        }
    }

    private static string StarterContent(string path) => LanguageService.FromPath(path).Id switch
    {
        "csharp" => $"namespace MyProject;\n\npublic class {Path.GetFileNameWithoutExtension(path)}\n{{\n    \n}}\n",
        "luau" => "--!strict\n\nlocal module = {}\n\n\nreturn module\n",
        "lua" => "-- " + Path.GetFileName(path) + "\n\n",
        "html" => "<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n    <meta charset=\"utf-8\">\n    <meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n    <title>" + Path.GetFileNameWithoutExtension(path) + "</title>\n</head>\n<body>\n    \n</body>\n</html>\n",
        _ => "",
    };

    [RelayCommand]
    private void OpenDailyNote()
    {
        if (!EnsureVault()) return;
        string folder = Path.Combine(Vault.RootPath!, Settings.DailyNotesFolder);
        string path = Path.Combine(folder, DateTime.Today.ToString("yyyy-MM-dd") + ".md");
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(folder);
            string templatePath = Path.Combine(Vault.RootPath!, Settings.TemplatesFolder, "Daily.md");
            string content = File.Exists(templatePath)
                ? ApplyTemplate(File.ReadAllText(templatePath), Path.GetFileNameWithoutExtension(path))
                : $"# {DateTime.Today:dddd, MMMM d, yyyy}\n\n## 🎯 Today\n- [ ] \n\n## 📝 Notes\n\n\n## 💡 Bad ideas worth exploring\n\n";
            AtomicFile.WriteAllText(path, content);
            Vault.UpdateNote(path, content);
            RebuildTree();
        }
        OpenFile(path);
    }

    public static string ApplyTemplate(string template, string title) => template
        .Replace("{{title}}", title)
        .Replace("{{date}}", DateTime.Now.ToString("yyyy-MM-dd"))
        .Replace("{{time}}", DateTime.Now.ToString("HH:mm"))
        .Replace("{{datetime}}", DateTime.Now.ToString("yyyy-MM-dd HH:mm"))
        .Replace("{{weekday}}", DateTime.Now.ToString("dddd"));

    public IEnumerable<string> TemplateFiles()
    {
        if (Vault.RootPath is null) return Enumerable.Empty<string>();
        string dir = Path.Combine(Vault.RootPath, Settings.TemplatesFolder);
        return Directory.Exists(dir) ? Directory.GetFiles(dir, "*.md") : Enumerable.Empty<string>();
    }

    private bool EnsureVault()
    {
        if (Vault.IsOpen) return true;
        ShowToast("Open a vault first (Ctrl+Shift+O). Any folder works!");
        return false;
    }

    // ================================================================== rename / delete

    [RelayCommand]
    private void Rename(FileNodeViewModel? node)
    {
        node ??= SelectedNode;
        if (node is null) return;
        string current = node.IsNote ? Path.GetFileNameWithoutExtension(node.FullPath) : node.Name;
        string? newName = Dialogs.Prompt("Rename", $"New name for \"{node.Name}\"", current);
        if (string.IsNullOrWhiteSpace(newName) || newName == current) return;
        if (node.IsNote && !newName.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) newName += ".md";

        string newPath = Path.Combine(Path.GetDirectoryName(node.FullPath)!, newName.Trim());
        try
        {
            var backlinks = node.IsNote ? Vault.GetBacklinks(node.FullPath).ToList() : new List<NoteInfo>();
            var movedFiles = node.IsDirectory
                ? Directory.EnumerateFiles(node.FullPath, "*", SearchOption.AllDirectories).ToList()
                : new List<string> { node.FullPath };
            var reopenVideo = Video.LetGo(node.FullPath);
            string videoIn = node.FullPath;
            try
            {
                if (node.IsDirectory) Directory.Move(node.FullPath, newPath);
                else File.Move(node.FullPath, newPath);
                videoIn = newPath;
                Video.Moved(node.FullPath, newPath);
            }
            finally { reopenVideo?.Invoke(videoIn); }
            foreach (var f in movedFiles) Snapshots.Move(f, newPath + f[node.FullPath.Length..]);

            // Keep open tabs pointing at the right place.
            foreach (var doc in Documents)
            {
                if (doc.FilePath.Equals(node.FullPath, StringComparison.OrdinalIgnoreCase)) doc.FilePath = newPath;
                else if (node.IsDirectory && doc.FilePath.StartsWith(node.FullPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    doc.FilePath = newPath + doc.FilePath[node.FullPath.Length..];
            }

            if (node.IsNote)
            {
                Vault.RemoveNote(node.FullPath);
                Vault.IndexFile(newPath);
                if (backlinks.Count > 0 && Dialogs.Confirm("Update links?",
                        $"{backlinks.Count} note(s) link to \"{Path.GetFileNameWithoutExtension(node.FullPath)}\". Update those links to the new name?"))
                    UpdateLinks(backlinks, Path.GetFileNameWithoutExtension(node.FullPath), Path.GetFileNameWithoutExtension(newPath));
            }
            RebuildTree();
        }
        catch (Exception ex) { ShowToast($"⚠ Rename failed: {ex.Message}"); }
    }

    private void UpdateLinks(IEnumerable<NoteInfo> notes, string oldName, string newName)
    {
        var pattern = new Regex(@"(!?\[\[)" + Regex.Escape(oldName) + @"(?=[\]\|#])", RegexOptions.IgnoreCase);
        int changed = 0;
        foreach (var note in notes)
        {
            var open = Documents.FirstOrDefault(d => d.FilePath.Equals(note.Path, StringComparison.OrdinalIgnoreCase));
            string text = open?.Document.Text ?? AtomicFile.ReadAllText(note.Path);
            string updated = pattern.Replace(text, "$1" + newName);
            if (updated == text) continue;
            if (open is not null) { open.ReplaceAll(updated); open.Save("before-link-update", forceSnapshot: true); }
            else
            {
                Snapshots.Take(note.Path, text, "before-link-update", force: true);
                AtomicFile.WriteAllText(note.Path, updated);
                Vault.UpdateNote(note.Path, updated);
            }
            changed++;
        }
        ShowToast($"🔗 Updated links in {changed} note(s)");
    }

    [RelayCommand]
    private void Delete(FileNodeViewModel? node)
    {
        node ??= SelectedNode;
        if (node is null) return;
        if (!Dialogs.Confirm("Move to Recycle Bin?", $"\"{node.Name}\" will be moved to the Recycle Bin.", "Delete")) return;
        try
        {
            foreach (var doc in Documents.Where(d => d.FilePath.Equals(node.FullPath, StringComparison.OrdinalIgnoreCase)
                         || d.FilePath.StartsWith(node.FullPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).ToList())
                CloseDocumentNow(doc);
            Video.LetGo(node.FullPath);
            Video.Deleted(node.FullPath);

            if (node.IsDirectory)
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(node.FullPath,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            else
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(node.FullPath,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            Vault.RemoveNote(node.FullPath);
            RebuildTree();
        }
        catch (Exception ex) { ShowToast($"⚠ Delete failed: {ex.Message}"); }
    }

    [RelayCommand]
    private void RevealInExplorer(object? target)
    {
        string? path = target switch
        {
            FileNodeViewModel n => n.FullPath,
            DocumentViewModel d => d.FilePath,
            string s => s,
            _ => ActiveDocument?.FilePath ?? Vault.RootPath,
        };
        if (path is null) return;
        try { Process.Start("explorer.exe", File.Exists(path) ? $"/select,\"{path}\"" : $"\"{path}\""); }
        catch { }
    }

    [RelayCommand]
    private void CopyPath(object? target)
    {
        string? path = target switch { FileNodeViewModel n => n.FullPath, DocumentViewModel d => d.FilePath, _ => ActiveDocument?.FilePath };
        if (path is null) return;
        Clipboard.SetText(path);
        ShowToast("📋 Path copied");
    }

    [RelayCommand]
    private void CopyWikiLink(object? target)
    {
        string? path = target switch { FileNodeViewModel n => n.FullPath, DocumentViewModel d => d.FilePath, _ => ActiveDocument?.FilePath };
        if (path is null) return;
        Clipboard.SetText($"[[{Path.GetFileNameWithoutExtension(path)}]]");
        ShowToast("🔗 Wiki link copied");
    }

    // ================================================================== tabs

    [RelayCommand]
    private void Save() => ActiveDocument?.Save();

    [RelayCommand]
    private void SaveAll()
    {
        foreach (var d in Documents.Where(d => d.IsDirty)) d.Save();
    }

    [RelayCommand]
    private void CloseDocument(DocumentViewModel? doc)
    {
        doc ??= ActiveDocument;
        if (doc is null) return;
        if (doc.IsDirty)
        {
            var answer = Dialogs.AskSave(doc.FileName);
            if (answer is null) return;
            if (answer == true && !doc.Save()) return;
        }
        CloseDocumentNow(doc);
    }

    private void CloseDocumentNow(DocumentViewModel doc)
    {
        int index = Documents.IndexOf(doc);
        doc.StopTimers();
        Drafts.Delete(doc.FilePath);   // saved or deliberately discarded by now
        Documents.Remove(doc);
        if (ActiveDocument == doc)
            ActiveDocument = Documents.Count == 0 ? null : Documents[Math.Clamp(index, 0, Documents.Count - 1)];
        OnPropertyChanged(nameof(HasDocuments));
        OnPropertyChanged(nameof(ShowTabStrip));
    }

    [RelayCommand]
    private void CloseOthers(DocumentViewModel? keep)
    {
        keep ??= ActiveDocument;
        foreach (var d in Documents.Where(d => d != keep).ToList()) CloseDocument(d);
    }

    [RelayCommand]
    private async Task CloseAll() => await CloseAllDocumentsAsync();

    /// <summary>Closes every tab, asking about unsaved ones. Returns false if the user cancelled.</summary>
    public Task<bool> CloseAllDocumentsAsync()
    {
        if (!ConfirmUnsaved()) return Task.FromResult(false);
        foreach (var d in Documents.ToList()) CloseDocumentNow(d);
        return Task.FromResult(true);
    }

    /// <summary>Handles unsaved docs before closing the app or vault. Autosave users never see a prompt.</summary>
    public bool ConfirmUnsaved()
    {
        var dirty = Documents.Where(d => d.IsDirty).ToList();
        if (dirty.Count == 0) return true;
        if (Settings.AutoSave) { foreach (var d in dirty) d.Save(); return true; }
        var answer = Dialogs.AskSave(dirty.Count == 1 ? dirty[0].FileName : $"{dirty.Count} files");
        if (answer is null) return false;
        if (answer == true) foreach (var d in dirty) d.Save();
        else foreach (var d in dirty) d.Document.UndoStack.MarkAsOriginalFile();
        return true;
    }

    [RelayCommand]
    private void NextTab() => CycleTab(+1);

    [RelayCommand]
    private void PreviousTab() => CycleTab(-1);

    private void CycleTab(int dir)
    {
        if (Documents.Count == 0) return;
        int i = ActiveDocument is null ? 0 : Documents.IndexOf(ActiveDocument);
        ActiveDocument = Documents[(i + dir + Documents.Count) % Documents.Count];
    }

    [RelayCommand]
    private void ReopenClosedTab()
    {
        var path = Settings.RecentFiles.FirstOrDefault(f => File.Exists(f) && Documents.All(d => !d.FilePath.Equals(f, StringComparison.OrdinalIgnoreCase)));
        if (path is not null) OpenFile(path);
    }

    // ================================================================== layout

    [RelayCommand]
    private void ShowPanel(string panel) => Layout.Toggle(panel);

    [RelayCommand]
    private void ToggleSidebar() => Layout.ToggleSide(DockSide.Left);

    [RelayCommand]
    private void ToggleRightPanel() => Layout.ToggleSide(DockSide.Right);

    /// <summary>F11. In Focus mode F11 leaves Focus instead (it's the "get me out" key in both).</summary>
    [RelayCommand]
    private void ToggleZen()
    {
        if (IsFocusMode) { IsFocusMode = false; return; }
        IsZenMode = !IsZenMode;
    }

    partial void OnIsZenModeChanged(bool value) => NotifyMiniPlayer();

    // ================================================================== focus mode

    /// <summary>Full screen, one centred column, nothing else. Ctrl+Shift+F11; Esc or F11 to leave.</summary>
    [ObservableProperty] private bool _isFocusMode;
    [ObservableProperty] private string _focusStatus = "";
    [ObservableProperty] private double _focusProgress;

    public FocusSession? Focus { get; private set; }
    private DispatcherTimer? _focusTimer;
    private bool _focusStartedMusic;

    /// <summary>The goal was met: the window shows its bar for a moment.</summary>
    public event Action? FocusGoalReached;

    /// <summary>Dim / typewriter changed: open editors re-apply Focus.</summary>
    public event Action? FocusOptionsChanged;

    public bool HasFocusGoal => Focus?.Goal is FocusGoalKind.Words or FocusGoalKind.Minutes;

    public bool FocusDim
    {
        get => Settings.FocusDim;
        set { Settings.FocusDim = value; OnPropertyChanged(); FocusOptionsChanged?.Invoke(); }
    }

    public bool FocusTypewriter
    {
        get => Settings.FocusTypewriter;
        set { Settings.FocusTypewriter = value; OnPropertyChanged(); FocusOptionsChanged?.Invoke(); }
    }

    public bool FocusSoundtrack
    {
        get => Settings.FocusSoundtrack;
        set
        {
            Settings.FocusSoundtrack = value;
            OnPropertyChanged();
            if (IsFocusMode && value && !Music.IsPlaying && Music.HasTracks) { Music.TogglePlay(); _focusStartedMusic = true; }
        }
    }

    [RelayCommand]
    private void ToggleFocus() => IsFocusMode = !IsFocusMode;

    [RelayCommand]
    private void ExitFocus() => IsFocusMode = false;

    /// <summary>"Words:500", "Minutes:25" or "None". Restarts the count from now.</summary>
    [RelayCommand]
    private void SetFocusGoal(string spec)
    {
        var parts = (spec ?? "None").Split(':');
        Settings.FocusGoal = Enum.TryParse<FocusGoalKind>(parts[0], true, out var k) ? k.ToString() : "None";
        if (parts.Length > 1 && int.TryParse(parts[1], out int n) && n > 0) Settings.FocusGoalTarget = n;
        if (IsFocusMode) StartFocusSession();
    }

    partial void OnIsFocusModeChanged(bool value)
    {
        NotifyMiniPlayer();
        OnPropertyChanged(nameof(ShowTabStrip));
        if (value)
        {
            StartFocusSession();
            _focusTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => TickFocus(), Dispatcher.CurrentDispatcher);
            _focusTimer.Start();
            _focusStartedMusic = false;
            if (Settings.FocusSoundtrack && !Music.IsPlaying && Music.HasTracks) { Music.TogglePlay(); _focusStartedMusic = true; }
        }
        else
        {
            _focusTimer?.Stop();
            if (Focus is { } f && f.WordsWritten > 0) ShowToast($"✍ Focus session: {f.Describe(DateTime.UtcNow)}");
            Focus = null;
            OnPropertyChanged(nameof(HasFocusGoal));
            // Only stop the music we started; if it was already playing, it keeps going.
            if (_focusStartedMusic && Music.IsPlaying) Music.TogglePlay();
            _focusStartedMusic = false;
        }
    }

    private void StartFocusSession()
    {
        var kind = Enum.TryParse<FocusGoalKind>(Settings.FocusGoal, true, out var k) ? k : FocusGoalKind.None;
        Focus = new FocusSession(kind, Settings.FocusGoalTarget, DateTime.UtcNow);
        foreach (var d in Documents) Focus.Observe(d.FilePath, d.WordCount);
        OnPropertyChanged(nameof(HasFocusGoal));
        TickFocus();
    }

    /// <summary>Once a second while focusing: word counts in, status and progress out.</summary>
    private void TickFocus()
    {
        if (Focus is not { } f) return;
        foreach (var d in Documents.Where(d => d.IsMarkdown)) f.Observe(d.FilePath, d.WordCount);
        var now = DateTime.UtcNow;
        FocusStatus = f.Describe(now);
        FocusProgress = f.Progress(now);
        if (f.JustReached(now)) FocusGoalReached?.Invoke();
    }

    /// <summary>The tab strip hides in Focus mode.</summary>
    public bool ShowTabStrip => HasDocuments && !IsFocusMode;

    // ================================================================== mini player

    /// <summary>The bar along the bottom: shown once something is playing, unless you hid it (or Zen hides it).</summary>
    public bool IsMiniPlayerVisible => Music.HasCurrentTrack && !Settings.MiniPlayerHidden && !IsZenMode && !IsFocusMode;

    /// <summary>The View menu tick: on unless you hid it.</summary>
    public bool IsMiniPlayerEnabled => !Settings.MiniPlayerHidden;

    /// <summary>The little ♫ in the status bar that brings the hidden mini player back.</summary>
    public bool IsMiniPlayerHidden => Music.HasCurrentTrack && Settings.MiniPlayerHidden;

    /// <summary>Show the Music panel wherever it lives (the mini player's title and ♫ do this).</summary>
    [RelayCommand]
    private void OpenMusicPanel() => Layout.Show("Music");

    /// <summary>A video was opened. Zen and Focus hide the panels, so they end, unless it has its own window.</summary>
    // Media keys while BadVault has the focus, when Windows' own media controls aren't there.
    [RelayCommand]
    private void MediaPlayPause() { if (VideoHasMediaKeys) Video.TogglePlay(); else Music.TogglePlay(); }

    [RelayCommand]
    private void MediaNext() { if (!VideoHasMediaKeys) Music.Next(); else if (Video.HasNext) Video.NextInFolder(); }

    [RelayCommand]
    private void MediaPrevious() { if (!VideoHasMediaKeys) Music.Previous(); else if (Video.HasPrevious) Video.PreviousInFolder(); }

    private void ShowVideoPanel()
    {
        if (Layout.SideOf("Video") != DockSide.Floating) IsZenMode = IsFocusMode = false;
        Layout.Show("Video");
    }

    /// <summary>The equalizer popup hangs off the Music panel, so show that first.</summary>
    [RelayCommand]
    private void OpenSoundSettings()
    {
        OpenMusicPanel();
        System.Windows.Application.Current.Dispatcher.BeginInvoke(() => Music.Sound.IsOpen = true, System.Windows.Threading.DispatcherPriority.Background);
    }

    [RelayCommand]
    private void ToggleMiniPlayer()
    {
        Settings.MiniPlayerHidden = !Settings.MiniPlayerHidden;
        NotifyMiniPlayer();
    }

    private void NotifyMiniPlayer()
    {
        OnPropertyChanged(nameof(IsMiniPlayerVisible));
        OnPropertyChanged(nameof(IsMiniPlayerHidden));
        OnPropertyChanged(nameof(IsMiniPlayerEnabled));
    }

    [RelayCommand]
    private void CycleViewMode() => ActiveDocument?.CycleViewModeCommand.Execute(null);

    [RelayCommand]
    private void SetViewMode(string mode)
    {
        if (ActiveDocument is { IsMarkdown: true } d && Enum.TryParse<ViewMode>(mode, out var m)) d.ViewMode = m;
    }

    // ================================================================== search

    private async Task RunSearchAsync()
    {
        _searchCts?.Cancel();
        SearchResults.Clear();
        if (string.IsNullOrWhiteSpace(SearchQuery) || !Vault.IsOpen) { SearchSummary = ""; return; }

        var cts = _searchCts = new CancellationTokenSource();
        IsSearching = true;
        try
        {
            var matches = await Vault.SearchAsync(SearchQuery, SearchMatchCase, SearchRegex, cts.Token);
            if (cts.IsCancellationRequested) return;
            foreach (var group in matches.GroupBy(m => m.Path))
            {
                SearchResults.Add(new SearchFileGroup
                {
                    Path = group.Key,
                    RelativePath = Vault.RelativePath(group.Key),
                    Hits = group.Take(50).Select(ToHit).ToList(),
                });
            }
            int files = SearchResults.Count;
            SearchSummary = matches.Count == 0 ? "No results" : $"{matches.Count} result{(matches.Count == 1 ? "" : "s")} in {files} file{(files == 1 ? "" : "s")}";
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (_searchCts == cts) IsSearching = false;
        }
    }

    private static SearchHit ToHit(SearchMatch m)
    {
        // Trim long lines around the match so the snippet stays readable.
        string line = m.LineText;
        int start = Math.Max(0, m.Column - 40);
        string before = (start > 0 ? "…" : "") + line[start..m.Column].TrimStart();
        string match = line.Substring(m.Column, m.Length);
        int afterEnd = Math.Min(line.Length, m.Column + m.Length + 80);
        string after = line[(m.Column + m.Length)..afterEnd] + (afterEnd < line.Length ? "…" : "");
        return new SearchHit { Path = m.Path, Line = m.Line, Column = m.Column + 1, Length = m.Length, Before = before, Match = match, After = after };
    }

    [RelayCommand]
    private void OpenSearchHit(SearchHit? hit)
    {
        if (hit is not null) OpenAndGoTo(hit.Path, hit.Line, hit.Column, hit.Length);
    }

    [RelayCommand]
    private void SearchInVault(string? text)
    {
        Layout.Show("Search");
        if (!string.IsNullOrEmpty(text)) SearchQuery = text;
        FocusSearchRequested?.Invoke();
    }

    public event Action? FocusSearchRequested;

    // ================================================================== tags + links

    public void RefreshTags()
    {
        string? selected = SelectedTag?.Name;
        Tags.Clear();
        foreach (var (tag, count) in Vault.GetTags()) Tags.Add(new TagItem { Name = tag, Count = count });
        if (selected is not null) SelectedTag = Tags.FirstOrDefault(t => t.Name == selected);
    }

    public void RefreshLinks()
    {
        Backlinks.Clear();
        OutgoingLinks.Clear();
        var doc = ActiveDocument;
        if (doc is null || !doc.IsMarkdown || !Vault.IsOpen) return;

        string name = Path.GetFileNameWithoutExtension(doc.FilePath);
        foreach (var note in Vault.GetBacklinks(doc.FilePath))
        {
            // Show the line that mentions us, for context.
            string? context = note.Content.Split('\n').FirstOrDefault(l => l.Contains("[[" + name, StringComparison.OrdinalIgnoreCase))?.Trim();
            Backlinks.Add(new NoteLink { Path = note.Path, Context = context });
        }

        foreach (Match m in VaultService.WikiLinkRegex().Matches(doc.Document.Text))
        {
            string target = m.Groups["target"].Value.Trim();
            string? path = Vault.ResolveLink(target);
            if (OutgoingLinks.Any(l => l.Context == target)) continue;
            OutgoingLinks.Add(new NoteLink { Path = path ?? Path.Combine(Vault.RootPath!, target + ".md"), Context = target + (path is null ? "  (not created yet)" : "") });
        }
    }

    [RelayCommand]
    private void OpenTagItem(TagItem? tag)
    {
        if (tag is not null) SelectedTag = tag;
    }

    // ================================================================== themes

    private void OnThemeChanged()
    {
        foreach (var d in Documents) d.RefreshGlyph();
        foreach (var n in AllNodes(RootNodes)) n.RefreshGlyph();
    }

    /// <summary>Switches theme (keeping any accent override) and remembers it.</summary>
    [RelayCommand]
    public void SetTheme(string name)
    {
        Settings.Theme = name;
        ThemeService.Apply(name, Settings.AccentOverride);
        Settings.Save();
        ShowToast($"🎨 {ThemeService.Current.Name} theme");
    }

    /// <summary>Open the Theme Browser; keeps the chosen theme and any favourites starred there.</summary>
    [RelayCommand]
    public void BrowseThemes()
    {
        var chosen = Views.Dialogs.BrowseThemes(Settings.Theme, Settings.AccentOverride, Settings.FavoriteThemes);
        if (chosen is not null) SetTheme(chosen);
        else Settings.Save();   // favourites may have changed
    }

    /// <summary>Show a theme without keeping it (command palette preview).</summary>
    public void PreviewTheme(string name) => ThemeService.Apply(name, Settings.AccentOverride);

    /// <summary>Put the saved theme back after a preview.</summary>
    public void EndThemePreview()
    {
        if (!ThemeService.Current.Name.Equals(Settings.Theme, StringComparison.OrdinalIgnoreCase))
            ThemeService.Apply(Settings.Theme, Settings.AccentOverride);
    }

    // ================================================================== safety: history + recovery

    private void ApplyHistorySettings()
    {
        Snapshots.MinInterval = TimeSpan.FromMinutes(Math.Max(1, Settings.HistoryIntervalMinutes));
        Snapshots.MaxPerFile = Math.Max(1, Settings.HistoryMaxVersions);
        Snapshots.MaxAge = TimeSpan.FromDays(Math.Max(1, Settings.HistoryMaxAgeDays));
    }

    /// <summary>
    /// Startup: any draft still on disk means BadVault didn't close properly while that file had
    /// unsaved changes. Put the text back as an unsaved, undoable edit. Returns how many were recovered.
    /// </summary>
    public int RecoverDrafts()
    {
        int recovered = 0;
        var problems = new List<string>();
        foreach (var draft in Drafts.All())
        {
            try
            {
                string name = Path.GetFileName(draft.Path);
                if (!File.Exists(draft.Path))
                {
                    if (!Directory.Exists(Path.GetDirectoryName(draft.Path))) { problems.Add(name); continue; }
                    AtomicFile.WriteAllText(draft.Path, "");   // recreate, then recover into it below
                }
                else if (AtomicFile.ReadAllText(draft.Path) == draft.Text)
                {
                    Drafts.Delete(draft.Path);   // it did get saved after all
                    continue;
                }

                // If the file also changed after the draft was taken, keep that version too.
                if (draft.DiskWriteUtc is { } stamp && File.GetLastWriteTimeUtc(draft.Path) != stamp)
                    Snapshots.Take(draft.Path, AtomicFile.ReadAllText(draft.Path), "before-recovery", force: true);

                var doc = OpenFile(draft.Path, activate: recovered == 0);
                if (doc is null) { problems.Add(name); continue; }
                doc.ApplyRecoveredText(draft.Text);
                recovered++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problems.Add(Path.GetFileName(draft.Path));
            }
        }

        if (recovered > 0)
            ShowToast($"♻ Recovered unsaved changes in {recovered} file(s). Ctrl+Z steps back to the saved version.");
        if (problems.Count > 0)
            ShowToast($"⚠ Couldn't recover {string.Join(", ", problems)}. The drafts are kept in {Drafts.Root}");
        return recovered;
    }

    [RelayCommand]
    private void ShowHistory(DocumentViewModel? doc)
    {
        doc ??= ActiveDocument;
        if (doc is null) { ShowToast("Open a file to see its history"); return; }
        Dialogs.ShowHistory(doc);
    }

    // ================================================================== misc commands

    [RelayCommand]
    private void OpenSettings()
    {
        var leftAlone = Settings.MusicLeftAlone;
        if (Dialogs.ShowSettings(Settings))
        {
            if (!Settings.MusicLeftAlone.SequenceEqual(leftAlone)) Music.LeftAloneChanged();
            foreach (var d in Documents) d.Host?.ApplySettings();
            ApplyHistorySettings();
            Settings.Save();
            ShowToast("⚙ Settings saved");
        }
    }

    [RelayCommand]
    private void GoToLine()
    {
        if (ActiveDocument is null) return;
        string? input = Dialogs.Prompt("Go to line", $"Line number (1 – {ActiveDocument.LineCount})", ActiveDocument.CaretLine.ToString());
        if (int.TryParse(input, out int line)) ActiveDocument.Host?.GoTo(line);
    }

    [RelayCommand]
    private void FindReplace() => ActiveDocument?.Host?.ShowFindReplace();

    [RelayCommand]
    private void InsertTimestamp() => ActiveDocument?.Host?.InsertText(DateTime.Now.ToString("yyyy-MM-dd HH:mm"));

    [RelayCommand]
    private void OpenOutlineItem(Editor.OutlineItem? item)
    {
        if (item is not null) ActiveDocument?.Host?.GoTo(item.Line);
    }

    [RelayCommand]
    private void OpenRandomNote()
    {
        var notes = Vault.Notes.ToList();
        if (notes.Count == 0) return;
        OpenFile(notes[Random.Shared.Next(notes.Count)].Path);
        ShowToast("🎲 Random note. Serendipity!");
    }

    // ================================================================== command registry (palette)

    /// <summary>Every command, with one per playlist (those come and go, so they're made when asked for).</summary>
    public IEnumerable<PaletteCommand> AllCommands => Commands.Concat(Music.Playlists.Items.Select(list =>
        new PaletteCommand($"Music: Play “{list.Name}”", null, list.Glyph, () => { OpenMusicPanel(); Music.PlayList(list); })));

    private void RegisterCommands()
    {
        void Add(string title, string? shortcut, string glyph, Action run) => Commands.Add(new PaletteCommand(title, shortcut, glyph, run));

        Add("Vault: Open Folder as Vault…", "Ctrl+Shift+O", Icons.Vault, () => OpenVaultCommand.Execute(null));
        Add("Vault: Open Today's Daily Note", "Ctrl+Shift+D", Icons.DailyNote, OpenDailyNote);
        Add("Vault: Open Random Note", null, Icons.RandomNote, OpenRandomNote);
        Add("Vault: Refresh File Tree", null, Icons.Refresh, RebuildTree);
        Add("Vault: Reveal Vault in Explorer", null, Icons.Reveal, () => RevealInExplorer(Vault.RootPath));
        Add("File: New Note", "Ctrl+N", Icons.NewNote, () => NewNote(null));
        Add("File: New File…", "Ctrl+Shift+N", Icons.NewFile, () => NewFile(null));
        Add("File: New Folder", null, Icons.NewFolder, () => NewFolder(null));
        Add("File: Open File…", "Ctrl+O", Icons.OpenFile, OpenFileDialog);
        Add("File: Save", "Ctrl+S", Icons.Save, Save);
        Add("File: Save All", "Ctrl+Shift+S", Icons.Save, SaveAll);
        Add("File: Close Tab", "Ctrl+W", Icons.Close, () => CloseDocument(null));
        Add("File: Close Other Tabs", null, Icons.Close, () => CloseOthers(null));
        Add("File: Reopen Closed Tab", "Ctrl+Shift+T", Icons.Undo, ReopenClosedTab);
        Add("File: History (earlier versions)", "Ctrl+Shift+H", Icons.History, () => ShowHistory(null));
        Add("Theme: Browse Themes\u2026", null, Icons.Theme, BrowseThemes);
        // Arrowing through these in the palette previews the theme (see CommandPaletteViewModel).
        foreach (var theme in ThemeService.All.ToList())
            Commands.Add(new PaletteCommand($"Theme: {theme.Name}", null, Icons.Theme, () => SetTheme(theme.Name)) { PreviewTheme = theme.Name });
        Add("File: Rename Selected", "F2", Icons.Rename, () => Rename(null));
        Add("File: Reveal Active File in Explorer", null, Icons.Reveal, () => RevealInExplorer(null));
        Add("File: Copy Path of Active File", null, Icons.CopyPath, () => CopyPath(null));
        Add("File: Copy Wiki Link to Active Note", null, Icons.WikiLink, () => CopyWikiLink(null));
        Add("Edit: Find in File", "Ctrl+F", Icons.Search, () => ActiveDocument?.Host?.ShowFind());
        Add("Edit: Find and Replace", "Ctrl+H", Icons.FindReplace, FindReplace);
        Add("Edit: Go to Line…", "Ctrl+G", Icons.GoToLine, GoToLine);
        Add("Edit: Insert Timestamp", "Ctrl+Shift+;", Icons.Timestamp, InsertTimestamp);
        Add("Edit: Draw a Sketch…", "Ctrl+Alt+D", Icons.Scratchpad, () => Sketchpad.Open(this));
        Add("Edit: Insert Template…", null, Icons.Template, () => PaletteRequested?.Invoke("template"));
        Add("Search: Search in Vault", "Ctrl+Shift+F", Icons.Search, () => SearchInVault(null));
        Add("View: Toggle Sidebar", "Ctrl+B", Icons.SidebarLeft, ToggleSidebar);
        Add("View: Toggle Right Panel", "Ctrl+Shift+B", Icons.SidebarRight, ToggleRightPanel);
        Add("View: Zen Mode", "F11", Icons.ZenMode, ToggleZen);
        Add("View: Focus Mode", "Ctrl+Shift+F11", Icons.FocusMode, ToggleFocus);
        Add("Focus: Goal 500 Words", null, Icons.Goal, () => SetFocusGoal("Words:500"));
        Add("Focus: Goal 25 Minutes", null, Icons.Timestamp, () => SetFocusGoal("Minutes:25"));
        Add("Focus: No Goal", null, Icons.Close, () => SetFocusGoal("None"));
        Add("View: Markdown Edit / Split / Preview / Write", "Ctrl+E", Icons.Preview, CycleViewMode);
        foreach (var mode in new[] { ViewMode.Edit, ViewMode.Split, ViewMode.Preview, ViewMode.Write })
            Add($"View: {(mode == ViewMode.Write ? "Write (formatted editing)" : mode.ToString())}", null, mode == ViewMode.Write ? Icons.Edit : Icons.Preview,
                () => { if (ActiveDocument is { IsMarkdown: true } d) d.ViewMode = mode; });
        Add("View: Explorer", "Ctrl+Shift+E", Icons.Explorer, () => ShowPanel("Explorer"));
        Add("View: Tags", null, Icons.Tag, () => ShowPanel("Tags"));
        Add("View: Music Player", "Ctrl+Shift+M", Icons.Music, () => ShowPanel("Music"));
        Add("View: Video", null, Icons.Video, () => ShowPanel("Video"));
        Add("View: Sketchpad", null, Icons.Scratchpad, () => ShowPanel("Sketch"));
        Add("View: Outline", null, Icons.Outline, () => Layout.Show("Outline"));
        Add("View: Links", null, Icons.WebLink, () => Layout.Show("Links"));
        Add("View: Mini Player", null, Icons.Music, ToggleMiniPlayer);
        foreach (var id in PanelLayout.AllPanels)
        {
            string panel = id, title = PanelTabs[id].Title;
            Add($"Panel: Move {title} to the Left", null, Icons.MoveLeft, () => MovePanel(panel, DockSide.Left));
            Add($"Panel: Move {title} to the Right", null, Icons.MoveRight, () => MovePanel(panel, DockSide.Right));
            Add($"Panel: Pop Out {title}", null, Icons.PopOut, () => MovePanel(panel, DockSide.Floating));
        }
        Add("Video: Open…", null, Icons.OpenFile, () => Video.OpenVideoCommand.Execute(null));
        Add("Video: Play / Pause", null, Icons.Play, Video.TogglePlay);
        Add("Video: Link This Moment in the Note", "Ctrl+Alt+T", Icons.Timestamp, LinkMoment);
        Add("Video: Picture of This Moment into the Note", "Ctrl+Alt+P", Icons.InsertImage, () => _ = PictureMoment());
        Add("Video: Next in This Folder", null, Icons.Next, () => { if (Video.HasNext) Video.NextInFolder(); });
        Add("Video: Previous in This Folder", null, Icons.Previous, () => { if (Video.HasPrevious) Video.PreviousInFolder(); });
        Add("Music: Play / Pause", "Ctrl+Alt+Space", Icons.Play, Music.TogglePlay);
        Add("Music: Next Track", "Ctrl+Alt+Right", Icons.Next, Music.Next);
        Add("Music: Previous Track", "Ctrl+Alt+Left", Icons.Previous, Music.Previous);
        Add("Music: Toggle Shuffle", null, Icons.Shuffle, () => Music.ToggleShuffleCommand.Execute(null));
        Add("Music: Equalizer and Loudness", null, Icons.Equalizer, OpenSoundSettings);
        Add("Music: Turn Equalizer On/Off", null, Icons.Equalizer, () => Music.Sound.EqOn = !Music.Sound.EqOn);
        Add("Music: Add Music Folder…", null, Icons.MusicFolder, () => Music.OpenFolderCommand.Execute(null));
        Add("Music: Newest Songs First", null, Icons.Sort, () => Music.SortByCommand.Execute(SongSort.Date));
        Add("Music: Highest Rated Songs First", null, Icons.Sort, () => Music.SortByCommand.Execute(SongSort.Rating));
        Add("Music: Most Played Songs First", null, Icons.Sort, () => Music.SortByCommand.Execute(SongSort.Plays));
        Add("Music: Recently Played Songs First", null, Icons.Sort, () => Music.SortByCommand.Execute(SongSort.LastPlayed));
        Add("Music: Group Songs by Month", null, Icons.Sort, () => Music.GroupByCommand.Execute(SongGrouping.Month));
        Add("Music: Group Songs by Folder", null, Icons.Sort, () => Music.GroupByCommand.Execute(SongGrouping.Folder));
        Add("Music: No Song Headings", null, Icons.Sort, () => Music.GroupByCommand.Execute(SongGrouping.None));
        Add("Music: Edit Tags of This Song…", null, Icons.TagEdit, () => { if (Music.CurrentTrack is { } t) _ = Music.EditTags([t]); });
        Add("Music: Organize Files…", null, Icons.Organize, () => Music.OrganizeShownCommand.Execute(null));
        Add("Music: Undo Organizing…", null, Icons.Undo, () => Music.UndoMovesCommand.Execute(null));
        Add("Music: Undo Tag Changes…", null, Icons.UndoChanges, () => Music.UndoTagsCommand.Execute(null));
        Add("Music: New Playlist…", null, Icons.Playlist, () => Music.Playlists.NewPlaylistCommand.Execute(null));
        Add("Music: New Smart Collection…", null, Icons.SmartCollection, () => Music.Playlists.NewSmartCommand.Execute(null));
        Add("Music: Import Playlists…", null, Icons.Import, () => Music.Playlists.ImportCommand.Execute(null));
        Add("Music: Look for New Songs", null, Icons.Refresh, () => Music.RescanCommand.Execute(null));
        Add("Music: Play a Track…", null, Icons.Music, () => PaletteRequested?.Invoke("!"));
        Add("Preferences: Settings", "Ctrl+,", Icons.Settings, OpenSettings);
    }

    /// <summary>Raised to open the palette in a given mode (">" commands, "" files, "!" music, "template").</summary>
    public event Action<string>? PaletteRequested;

    [RelayCommand]
    private void QuickOpen() => PaletteRequested?.Invoke("");

    [RelayCommand]
    private void ShowCommands() => PaletteRequested?.Invoke(">");
}
