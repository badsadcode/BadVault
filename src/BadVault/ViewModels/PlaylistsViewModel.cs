using System.Collections.ObjectModel;
using System.IO;
using BadVault.Services;
using BadVault.Views;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace BadVault.ViewModels;

/// <summary>A playlist or smart collection in the list, and how the user is looking at it.</summary>
public sealed partial class SongListItem : ObservableObject
{
    public Playlist? Playlist { get; init; }
    public SmartCollection? Smart { get; set; }
    public bool IsSmart => Smart is not null;
    public bool IsPlaylist => Playlist is not null;

    [ObservableProperty] private string _name = "";
    [ObservableProperty] private int _count;

    public string Glyph => IsSmart ? Icons.SmartCollection : Icons.Playlist;
    public string CountText => Count == 1 ? "1 song" : $"{Count:N0} songs";
    partial void OnCountChanged(int value) => OnPropertyChanged(nameof(CountText));

    // The order it is shown in, until the app closes. File: its own order.
    public SongSort Sort { get; set; }
    public bool SortReversed { get; set; }
    public SongGrouping Grouping { get; set; }
}

/// <summary>
/// Playlists (.m3u8 files) and smart collections (rules). The music view model shows and plays whichever is open;
/// this one keeps the list of them and everything you can do to them.
/// </summary>
public sealed partial class PlaylistsViewModel : ObservableObject
{
    private static readonly string FileFilter = "Playlists|" + string.Join(';', M3u.Extensions.Select(e => "*" + e));

    private readonly MusicViewModel _music;
    private readonly PlaylistStore _playlists = new(Path.Combine(AppSettings.AppDataDir, "playlists"));
    private readonly SmartCollectionStore _smart = new(Path.Combine(AppSettings.AppDataDir, "smart-collections.json"));
    /// <summary>Songs in playlists that aren't in the library (imported from elsewhere).</summary>
    private readonly Dictionary<string, TrackViewModel> _outside = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Playlists first, then smart collections.</summary>
    public ObservableCollection<SongListItem> Items { get; } = new();
    public string? Problem => _smart.Problem;

    public event Action<string>? Notify;
    /// <summary>A list's songs or rules changed.</summary>
    public event Action<SongListItem>? Changed;
    public event Action<SongListItem>? Deleted;

    public PlaylistsViewModel(MusicViewModel music)
    {
        _music = music;
        foreach (var p in _playlists.All) Items.Add(new SongListItem { Playlist = p, Name = p.Name });
        foreach (var c in _smart.All) Items.Add(new SongListItem { Smart = c, Name = c.Name });
    }

    // ------------------------------------------------------------------ what's in them

    /// <summary>A list's songs in its own order. Missing files are left out (but stay in the playlist).</summary>
    public List<TrackViewModel> SongsOf(SongListItem item)
    {
        if (item.Smart is { } smart) return smart.Pick(_music.Tracks, DateTime.UtcNow);
        var known = _music.Tracks.ToDictionary(t => t.Path, StringComparer.OrdinalIgnoreCase);
        var songs = new List<TrackViewModel>();
        foreach (var e in item.Playlist!.Entries)
            if ((known.GetValueOrDefault(e.Path) ?? Outside(e)) is { } t) songs.Add(t);
        return songs;
    }

    private TrackViewModel? Outside(PlaylistEntry e)
    {
        if (_outside.TryGetValue(e.Path, out var t)) return t;
        if (!File.Exists(e.Path)) return null;
        t = _outside[e.Path] = _music.LooseTrack(e.Path, e.Title);
        return t;
    }

    public int Missing(SongListItem item) => item.Playlist is { } p ? p.Entries.Count - SongsOf(item).Count : 0;

    /// <summary>Bring the numbers in the list up to date (when it is shown, and after a scan).</summary>
    public void RefreshCounts()
    {
        foreach (var i in Items) i.Count = i.Playlist?.Entries.Count ?? SongsOf(i).Count;
    }

    /// <summary>After a scan: playlists follow songs that were moved.</summary>
    public void Follow(IReadOnlyList<Song> library)
    {
        if (_playlists.Follow(library) > 0) foreach (var i in Items.Where(i => i.IsPlaylist)) Changed?.Invoke(i);
        RefreshCounts();
    }

    /// <summary>The organizer moved songs (where it was → where it is).</summary>
    public void Moved(IReadOnlyDictionary<string, string> moved)
    {
        foreach (var from in moved.Keys) _outside.Remove(from);
        if (_playlists.Move(moved) > 0) foreach (var i in Items.Where(i => i.IsPlaylist)) Changed?.Invoke(i);
    }

    private static PlaylistEntry Entry(TrackViewModel t) => new(t.Path, t.Artist.Length > 0 ? $"{t.Artist} - {t.Title}" : t.Title, t.DurationSeconds);

    // ------------------------------------------------------------------ playlists

    /// <summary>Make a playlist, with these songs in it. Asks for the name.</summary>
    public SongListItem? CreateWith(IReadOnlyList<TrackViewModel> songs)
    {
        string? name = Dialogs.Prompt("New playlist", songs.Count == 0 ? "What should it be called?" : $"A playlist with {Songs(songs.Count)}. What should it be called?", "Playlist");
        return string.IsNullOrWhiteSpace(name) ? null : Create(name, songs);
    }

    public SongListItem Create(string name, IReadOnlyList<TrackViewModel> songs)
    {
        var item = Insert(_playlists.Create(name, songs.Select(Entry)));
        Notify?.Invoke($"🎵 Made the playlist “{item.Name}”");
        return item;
    }

    [RelayCommand] private void NewPlaylist() => CreateWith([]);

    public void Add(SongListItem item, IReadOnlyList<TrackViewModel> songs)
    {
        if (item.Playlist is not { } p || songs.Count == 0) return;
        int added = _playlists.Add(p, songs.Select(Entry));
        item.Count = p.Entries.Count;
        Changed?.Invoke(item);
        Notify?.Invoke(added == 0 ? $"Already in “{item.Name}”" : $"🎵 Added {Songs(added)} to “{item.Name}”");
    }

    /// <summary>Take songs out of a playlist (the files stay where they are).</summary>
    public void Remove(SongListItem item, IReadOnlyList<TrackViewModel> songs)
    {
        if (item.Playlist is not { } p || songs.Count == 0) return;
        _playlists.Remove(p, songs.Select(t => t.Path));
        item.Count = p.Entries.Count;
        Changed?.Invoke(item);
    }

    /// <summary>Put a song before another one (null: last).</summary>
    public void Move(SongListItem item, TrackViewModel song, TrackViewModel? before)
    {
        if (item.Playlist is not { } p) return;
        _playlists.MoveBefore(p, song.Path, before?.Path);
        Changed?.Invoke(item);
    }

    [RelayCommand]
    private void Import()
    {
        var dlg = new OpenFileDialog { Title = "Import playlists", Filter = FileFilter, Multiselect = true };
        if (dlg.ShowDialog() == true) Import(dlg.FileNames);
    }

    public void Import(IEnumerable<string> files)
    {
        foreach (var f in files)
        {
            try
            {
                var (name, entries) = M3u.Load(f);
                var item = Insert(_playlists.Create(name ?? Path.GetFileNameWithoutExtension(f), entries));
                int missing = Missing(item);
                Notify?.Invoke($"🎵 Imported “{item.Name}”: {Songs(item.Count)}{(missing > 0 ? $", {missing:N0} of them missing" : "")}");
            }
            catch (Exception ex) { Notify?.Invoke($"Couldn't import {Path.GetFileName(f)}: {ex.Message}"); }
        }
    }

    /// <summary>Write a list as .m3u8, with paths relative to it. A smart collection is written as it is now.</summary>
    [RelayCommand]
    private void Export(SongListItem? item)
    {
        if (item is null) return;
        var dlg = new SaveFileDialog { Title = "Export playlist", Filter = "Playlist|*.m3u8", FileName = string.Concat(item.Name.Split(Path.GetInvalidFileNameChars())) + ".m3u8" };
        if (dlg.ShowDialog() == true) ExportTo(item, dlg.FileName);
    }

    public void ExportTo(SongListItem item, string file)
    {
        try
        {
            var entries = item.Playlist?.Entries ?? SongsOf(item).Select(Entry).ToList();
            AtomicFile.WriteAllText(file, M3u.Write(item.Name, entries, Path.GetDirectoryName(file)), new System.Text.UTF8Encoding(false));
            Notify?.Invoke($"Exported “{item.Name}”");
        }
        catch (Exception ex) { Notify?.Invoke("Couldn't export: " + ex.Message); }
    }

    private SongListItem Insert(Playlist p)
    {
        var item = new SongListItem { Playlist = p, Name = p.Name, Count = p.Entries.Count };
        Items.Insert(_playlists.All.ToList().IndexOf(p), item);
        return item;
    }

    // ------------------------------------------------------------------ smart collections

    [RelayCommand]
    private void NewSmart()
    {
        var start = new SmartCollection("", [new(RuleField.Rating, RuleOp.AtLeast, 4)]);
        if (CollectionEditorWindow.Edit(start, isNew: true, CountMatches) is { } made) AddSmart(made);
    }

    public SongListItem AddSmart(SmartCollection collection)
    {
        collection = _smart.Put(collection);
        var item = new SongListItem { Smart = collection, Name = collection.Name };
        item.Count = SongsOf(item).Count;
        Items.Add(item);
        return item;
    }

    [RelayCommand]
    private void EditSmart(SongListItem? item)
    {
        if (item?.Smart is not { } old || CollectionEditorWindow.Edit(old, isNew: false, CountMatches) is not { } edited) return;
        Replace(item, old, edited);
    }

    private void Replace(SongListItem item, SmartCollection old, SmartCollection edited)
    {
        item.Smart = _smart.Put(edited, old);
        item.Name = item.Smart.Name;
        item.Count = SongsOf(item).Count;
        Changed?.Invoke(item);
    }

    private int CountMatches(SmartCollection c) => c.Pick(_music.Tracks, DateTime.UtcNow).Count;

    // ------------------------------------------------------------------ both

    [RelayCommand]
    private void Rename(SongListItem? item)
    {
        if (item is null) return;
        string? name = Dialogs.Prompt("Rename", $"A new name for “{item.Name}”:", item.Name);
        if (string.IsNullOrWhiteSpace(name) || name == item.Name) return;
        if (item.Smart is { } smart) { Replace(item, smart, smart with { Name = name }); return; }
        _playlists.Rename(item.Playlist!, name);
        item.Name = item.Playlist!.Name;
        Items.Move(Items.IndexOf(item), _playlists.All.ToList().IndexOf(item.Playlist));
    }

    [RelayCommand]
    private void Delete(SongListItem? item)
    {
        if (item is null) return;
        string what = item.IsSmart ? "smart collection" : "playlist";
        if (Dialogs.Confirm($"Delete the {what}?", $"“{item.Name}” goes away. The songs themselves stay.", "Delete")) DeleteNow(item);
    }

    public void DeleteNow(SongListItem item)
    {
        if (item.Playlist is { } p) _playlists.Delete(p);
        else _smart.Delete(item.Smart!);
        Items.Remove(item);
        Deleted?.Invoke(item);
    }

    private static string Songs(int n) => n == 1 ? "1 song" : $"{n:N0} songs";
}
