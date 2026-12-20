using System.IO;
using BadVault.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BadVault.ViewModels;

/// <summary>Which songs the preview lists.</summary>
public enum OrganizeView { All, Moves, Problems }

/// <summary>One song in the preview: where it is and where it would go.</summary>
public sealed record OrganizeRow(PlannedMove Move)
{
    public string From => Below(Move.From);
    public string To => Below(Move.To);
    public bool IsMoving => Move.State == MoveState.Moves;
    public bool IsBlocked => Move.State == MoveState.Blocked;
    public string Glyph => Move.State switch { MoveState.Moves => Icons.MoveRight, MoveState.Blocked => Icons.Conflict, _ => Icons.Check };
    public string Note => Move.State == MoveState.Stays ? "Already right"
        : string.Join(" · ", new[] { Move.Note, Move.Beside.Count == 0 ? "" : $"with {string.Join(", ", Move.Beside.Select(b => Path.GetExtension(b.From)))}" }.Where(s => s.Length > 0));

    private string Below(string path) => Move.Root.Length > 0 ? path[Move.Root.Length..] : path;
}

/// <summary>
/// The organizer window: a pattern, and what it would do to the songs. It only plans; <see cref="MusicViewModel.OrganizeAsync"/>
/// moves them once the user presses the button.
/// </summary>
public sealed partial class OrganizeViewModel : ObservableObject
{
    public static readonly IReadOnlyList<(string Name, string Pattern)> Examples =
    [
        ("Artist, album and track number", "{albumartist}/[{album}/][{track:00} ]{title}"),
        ("Artist, year and album", "{albumartist}/[{year} - ][{album}/][{disc}-][{track:00} ]{title}"),
        ("A folder for every month", "{date:yyyy-MM}/{title}"),
        ("A folder for every genre", "[{genre}/]{title}"),
        ("Only rename: the title", "{folder}/{title}"),
        ("Only rename: artist and title", "{folder}/[{artist} - ]{title}"),
    ];

    private readonly IReadOnlyList<SongToMove> _songs;
    private readonly MovePlanner _planner;
    private CancellationTokenSource? _cancel;
    private Task _planning = Task.CompletedTask;

    [ObservableProperty] private string _pattern;
    /// <summary>Songs that would get the same name are numbered; otherwise the later ones stay.</summary>
    [ObservableProperty] private bool _number;
    [ObservableProperty] private string _error = "";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private OrganizeView _view;
    [ObservableProperty] private IReadOnlyList<OrganizeRow> _rows = [];
    /// <summary>What the pattern on screen does to the songs. Null while it is being worked out, or makes no sense.</summary>
    [ObservableProperty] private IReadOnlyList<PlannedMove>? _plan;

    public string Heading => _songs.Count == 1 ? "Organize 1 song" : $"Organize {_songs.Count:N0} songs";
    private int Count(MoveState state) => Plan?.Count(m => m.State == state) ?? 0;
    public bool CanApply => Count(MoveState.Moves) > 0;
    public string ApplyText => Count(MoveState.Moves) switch { 0 => "Move songs", 1 => "Move 1 song", var n => $"Move {n:N0} songs" };
    public string MovesText => $"Will move · {Count(MoveState.Moves):N0}";
    public string ProblemsText => $"Can't move · {Count(MoveState.Blocked):N0}";

    public bool ShowAll { get => View == OrganizeView.All; set { if (value) View = OrganizeView.All; } }
    public bool ShowMoves { get => View == OrganizeView.Moves; set { if (value) View = OrganizeView.Moves; } }
    public bool ShowProblems { get => View == OrganizeView.Problems; set { if (value) View = OrganizeView.Problems; } }

    public OrganizeViewModel(IReadOnlyList<SongToMove> songs, IEnumerable<string> musicFolders, string pattern, bool number, IEnumerable<string>? leftAlone = null)
    {
        _songs = songs;
        _planner = new MovePlanner(musicFolders, MusicViewModel.AudioExtensions, leftAlone);
        _pattern = pattern;
        _number = number;
        Replan(wait: 0);
    }

    /// <summary>For tests: the preview is up to date.</summary>
    public Task Planned => _planning;

    partial void OnPatternChanged(string value) => Replan(wait: 250); // typing: wait for a pause
    partial void OnNumberChanged(bool value) => Replan(wait: 0);
    partial void OnViewChanged(OrganizeView value)
    {
        ShowRows();
        foreach (var p in new[] { nameof(ShowAll), nameof(ShowMoves), nameof(ShowProblems) }) OnPropertyChanged(p);
    }

    partial void OnPlanChanged(IReadOnlyList<PlannedMove>? value)
    {
        foreach (var p in new[] { nameof(CanApply), nameof(ApplyText), nameof(MovesText), nameof(ProblemsText) }) OnPropertyChanged(p);
    }

    private void Replan(int wait)
    {
        _cancel?.Cancel();
        _cancel = new CancellationTokenSource();
        Plan = null; // the button must never act on an older pattern than the one on screen
        var pattern = NamePattern.Parse(Pattern, out string error);
        Error = error;
        if (pattern is null) { Summary = ""; Rows = []; return; }
        Summary = "Looking at your files…";
        _planning = PlanAsync(pattern, Number, wait, _planning, _cancel.Token);
    }

    private async Task PlanAsync(NamePattern pattern, bool number, int wait, Task before, CancellationToken cancel)
    {
        try
        {
            await before; // one at a time: the planner remembers the folders it saw
            await Task.Delay(wait, cancel);
            var plan = await Task.Run(() => _planner.Plan(_songs, pattern, number, cancel), cancel);
            if (cancel.IsCancellationRequested) return;
            Plan = plan;
            int stays = Count(MoveState.Stays), blocked = Count(MoveState.Blocked);
            Summary = !CanApply && blocked == 0 ? "All of them are where this pattern puts them"
                : $"{Count(MoveState.Moves):N0} will move" + (stays > 0 ? $", {stays:N0} already right" : "") + (blocked > 0 ? $", {blocked:N0} can't" : "");
            ShowRows();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Log("Organizer preview", ex);
            Summary = "";
            Error = "Couldn't work it out: " + ex.Message;
        }
    }

    private void ShowRows() => Rows = (Plan ?? []).Where(m => View switch
    {
        OrganizeView.Moves => m.State == MoveState.Moves,
        OrganizeView.Problems => m.State == MoveState.Blocked,
        _ => true,
    }).Select(m => new OrganizeRow(m)).ToList();
}
