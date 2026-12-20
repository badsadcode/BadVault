using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Threading;
using BadVault.Services;
using BadVault.Services.Audio;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BadVault.ViewModels;

/// <summary>One equalizer slider.</summary>
public sealed partial class EqBandViewModel(string label, Action changed) : ObservableObject
{
    public string Label { get; } = label;
    [ObservableProperty] private double _gain;
    public string GainText => Gain == 0 ? "0" : Gain.ToString("+0.#;−0.#");

    partial void OnGainChanged(double value)
    {
        OnPropertyChanged(nameof(GainText));
        changed();
    }
}

public sealed partial class EqPresetViewModel(EqPreset preset, bool isCustom) : ObservableObject
{
    public EqPreset Preset { get; } = preset;
    public string Name => Preset.Name;
    public bool IsCustom { get; } = isCustom;
    [ObservableProperty] private bool _isSelected;
}

/// <summary>
/// The player's sound settings: the 10-band equalizer with its presets, and loudness levelling (which measures
/// tracks in the background through <see cref="LoudnessLibrary"/>). The music view model says what is playing.
/// </summary>
public sealed partial class SoundViewModel : ObservableObject
{
    /// <summary>An "album" bigger than this is a tag shared by a whole collection; it is levelled per track.</summary>
    private const int MaxAlbumTracks = 60;

    private readonly AppSettings _settings;
    private readonly AudioEngine _engine;
    private readonly LoudnessLibrary _loudness;
    private readonly IEnumerable<TrackViewModel> _library;
    private TrackViewModel? _current, _queued;
    private bool _loading;

    public ObservableCollection<EqBandViewModel> Bands { get; } = new();
    public ObservableCollection<EqPresetViewModel> Presets { get; } = new();

    /// <summary>The popup in the Music panel is showing.</summary>
    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private string _newPresetName = "";
    [ObservableProperty] private string _levellingStatus = "";

    /// <summary>Raised when something worth a status-bar toast happens.</summary>
    public event Action<string>? Notify;

    public SoundViewModel(AppSettings settings, AudioEngine engine, IEnumerable<TrackViewModel> library)
    {
        _settings = settings;
        _engine = engine;
        _library = library;
        _loudness = new LoudnessLibrary(Path.Combine(AppSettings.AppDataDir, "loudness.json"), LoudnessScanner.Measure);
        var ui = Dispatcher.CurrentDispatcher;
        _loudness.Measured += _ => ui.BeginInvoke(ApplyLevels);

        _loading = true;
        for (int b = 0; b < Equalizer.BandCount; b++)
        {
            double hz = Equalizer.Frequencies[b], gain = settings.EqGains?.ElementAtOrDefault(b) ?? 0;
            Bands.Add(new EqBandViewModel(hz >= 1000 ? $"{hz / 1000:0}k" : $"{hz:0}", OnBandChanged)
            {
                Gain = double.IsFinite(gain) ? Math.Clamp(gain, -Equalizer.MaxGainDb, Equalizer.MaxGainDb) : 0,
            });
        }
        _loading = false;
        foreach (var p in EqPreset.BuiltIn) Presets.Add(new EqPresetViewModel(p, false));
        foreach (var (name, gains) in settings.EqPresets)
            if (gains?.Length == Equalizer.BandCount) Presets.Add(new EqPresetViewModel(new EqPreset(name, gains), true));
        ApplyEqualizer();
    }

    /// <summary>Anything here changes how music sounds (the button lights up).</summary>
    public bool IsActive => EqOn || Levelling != Levelling.Off;

    // ------------------------------------------------------------------ equalizer

    public bool EqOn
    {
        get => _settings.EqOn;
        set
        {
            if (_settings.EqOn == value) return;
            _settings.EqOn = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsActive));
            ApplyEqualizer();
        }
    }

    private void OnBandChanged()
    {
        if (_loading) return;
        EqOn = true; // moving a slider means you want to hear it
        ApplyEqualizer();
    }

    private void ApplyEqualizer()
    {
        var gains = Bands.Select(b => b.Gain).ToArray();
        _settings.EqGains = gains;
        _engine.SetEqualizer(EqOn ? gains : null);
        foreach (var p in Presets) p.IsSelected = p.Preset.Gains.SequenceEqual(gains);
    }

    [RelayCommand]
    public void UsePreset(EqPresetViewModel? preset)
    {
        if (preset is null) return;
        _loading = true;
        for (int b = 0; b < Bands.Count; b++) Bands[b].Gain = preset.Preset.Gains[b];
        _loading = false;
        EqOn = true;
        ApplyEqualizer();
    }

    /// <summary>Keep the current sliders under <see cref="NewPresetName"/> (an own preset of that name is replaced).</summary>
    [RelayCommand]
    public void SavePreset()
    {
        string name = NewPresetName.Trim();
        if (name.Length == 0) return;
        if (Presets.Any(p => !p.IsCustom && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            Notify?.Invoke($"“{name}” is a built-in preset. Pick another name");
            return;
        }
        if (Presets.FirstOrDefault(p => p.IsCustom && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } old) Forget(old);
        var gains = Bands.Select(b => b.Gain).ToArray();
        _settings.EqPresets[name] = gains;
        Presets.Add(new EqPresetViewModel(new EqPreset(name, gains), true));
        NewPresetName = "";
        ApplyEqualizer();
        Notify?.Invoke($"🎚 Saved the “{name}” preset");
    }

    [RelayCommand]
    public void DeletePreset(EqPresetViewModel? preset)
    {
        if (preset is not { IsCustom: true }) return;
        Forget(preset);
        Notify?.Invoke($"Deleted the “{preset.Name}” preset");
    }

    private void Forget(EqPresetViewModel preset)
    {
        _settings.EqPresets.Remove(preset.Name);
        Presets.Remove(preset);
    }

    // ------------------------------------------------------------------ loudness levelling

    public Levelling Levelling
    {
        get => Enum.TryParse<Levelling>(_settings.Levelling, out var l) ? l : Levelling.Off;
        set
        {
            if (Levelling == value) return;
            _settings.Levelling = value.ToString();
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsActive));
            MeasureWhatPlays();
            ApplyLevels();
        }
    }

    /// <summary>The player moved on: measure what's needed (the next track too, so it starts at the right level).</summary>
    public void SetPlaying(TrackViewModel? current, TrackViewModel? queued)
    {
        _current = current;
        _queued = queued;
        MeasureWhatPlays();
        ApplyLevels();
    }

    /// <summary>The gain for a track in dB, as far as we know it yet.</summary>
    public double LevelFor(TrackViewModel track)
    {
        if (Levelling == Levelling.Off || _loudness.Find(track.Path) is not { } info) return 0;
        return LoudnessMath.GainDb(Levelling, info, Levelling == Levelling.Album ? AlbumLoudness(track) : null);
    }

    /// <summary>Tags are about to change: what we know about the sound, to hand back to <see cref="AfterTagging"/>.</summary>
    public LoudnessInfo? BeforeTagging(string path) => _loudness.Find(path);
    public void AfterTagging(string path, LoudnessInfo? info) { if (info is not null) _loudness.Keep(path, info); }

    /// <summary>Songs were moved (where it was → where it is): no need to measure them again.</summary>
    public void Moved(IReadOnlyDictionary<string, string> moved) => _loudness.Move(moved);

    private void MeasureWhatPlays()
    {
        if (Levelling == Levelling.Off) { _loudness.Want([]); return; }
        var want = new List<TrackViewModel>();
        if (_current is not null) want.Add(_current);
        if (_queued is not null) want.Add(_queued);
        if (Levelling == Levelling.Album) foreach (var t in want.ToList()) want.AddRange(AlbumOf(t));
        _loudness.Want(want.Select(t => t.Path));
    }

    private void ApplyLevels()
    {
        if (_current is not null) _engine.SetLevel(_current.Path, LevelFor(_current));
        if (_queued is not null && _queued != _current) _engine.SetLevel(_queued.Path, LevelFor(_queued));
        LevellingStatus = Levelling == Levelling.Off || _current is null ? ""
            : _loudness.Find(_current.Path) is not null ? $"This song: {LevelFor(_current):+0.0;−0.0;0.0} dB"
            : _loudness.HasFailed(_current.Path) ? "This song couldn't be measured"
            : "Measuring this song…";
    }

    /// <summary>Same album tag in the same folder.</summary>
    private List<TrackViewModel> AlbumOf(TrackViewModel track)
    {
        if (track.Album.Length == 0) return [];
        string? folder = Path.GetDirectoryName(track.Path);
        var album = _library.Where(t => t.Album == track.Album && Path.GetDirectoryName(t.Path) == folder).Take(MaxAlbumTracks + 1).ToList();
        return album.Count > MaxAlbumTracks ? [] : album;
    }

    /// <summary>The album's tracks once all are measured (unreadable ones don't count); null until then.</summary>
    private List<LoudnessInfo>? AlbumLoudness(TrackViewModel track)
    {
        var known = new List<LoudnessInfo>();
        foreach (var t in AlbumOf(track))
        {
            if (_loudness.Find(t.Path) is { } info) known.Add(info);
            else if (!_loudness.HasFailed(t.Path)) return null;
        }
        return known;
    }
}
