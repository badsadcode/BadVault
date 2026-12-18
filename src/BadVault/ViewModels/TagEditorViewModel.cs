using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BadVault.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BadVault.ViewModels;

/// <summary>One box in the tag editor. For several songs with different values it starts empty and keeps them all.</summary>
public sealed partial class TagField : ObservableObject
{
    private readonly string _initial;
    private readonly bool _isNumber;

    public string Label { get; }
    public bool IsMixed { get; }
    [ObservableProperty] private string _text;
    /// <summary>Empty this field in every song (an empty box over different values means "keep them").</summary>
    [ObservableProperty] private bool _isCleared;
    [ObservableProperty] private bool _isEnabled = true;

    public string Hint => IsCleared ? "will be emptied" : IsMixed ? "different values, kept" : "";
    public bool CanClear => IsMixed && Text.Length == 0;

    public TagField(string label, IEnumerable<string> values, bool isNumber = false)
    {
        Label = label;
        _isNumber = isNumber;
        var different = values.Distinct().Take(2).ToList();
        IsMixed = different.Count > 1;
        _initial = _text = IsMixed ? "" : different.FirstOrDefault() ?? "";
    }

    partial void OnTextChanged(string value)
    {
        if (value.Length > 0) IsCleared = false;
        OnPropertyChanged(nameof(CanClear));
    }

    partial void OnIsClearedChanged(bool value) => OnPropertyChanged(nameof(Hint));

    public bool IsChanged => IsEnabled && (IsCleared || (IsMixed ? Text.Trim().Length > 0 : Text.Trim() != _initial.Trim()));
    public bool IsValid => !_isNumber || Text.Trim().Length == 0 || (uint.TryParse(Text.Trim(), out uint n) && n <= 9999);

    /// <summary>The new value, or null to leave the field alone.</summary>
    public string? Value => IsChanged ? Text.Trim() : null;
    public uint? Number => !IsChanged ? null : uint.TryParse(Text.Trim(), out uint n) ? n : 0;
}

/// <summary>Editing the tags and artwork of one song or many. Only what the user changes is written.</summary>
public sealed partial class TagEditorViewModel : ObservableObject
{
    private readonly int _count;

    public TagField Title { get; }
    public TagField Artist { get; }
    public TagField Album { get; }
    public TagField AlbumArtist { get; }
    public TagField Genre { get; }
    public TagField Track { get; }
    public TagField Disc { get; }
    public TagField Year { get; }
    private TagField[] Fields => [Title, Artist, Album, AlbumArtist, Genre, Track, Disc, Year];

    public bool IsMany => _count > 1;
    public bool IsOne => _count == 1;
    public string Heading { get; }
    public string? FolderImage { get; }
    public bool HasFolderImage => FolderImage is not null;

    /// <summary>Give the songs track numbers 1, 2, 3… in the order they have in the list.</summary>
    [ObservableProperty] private bool _numberInOrder;
    [ObservableProperty] private ImageSource? _picture;
    [ObservableProperty] private string _pictureNote = "";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private bool _canSave;

    private readonly ImageSource? _oldPicture;
    private readonly string _oldNote;

    /// <summary>Null: every song keeps its own artwork.</summary>
    public ArtChange? Art { get; private set; }
    public bool IsArtChanged => Art is not null;

    /// <param name="tags">The songs' tags, in list order.</param>
    /// <param name="picture">The artwork of a single song.</param>
    /// <param name="folder">Where to look for a cover image.</param>
    public TagEditorViewModel(IReadOnlyList<SongTags> tags, ImageSource? picture, string? folder)
    {
        _count = tags.Count;
        Title = new("Title", tags.Select(t => t.Title));
        Artist = new("Artist", tags.Select(t => t.Artist));
        Album = new("Album", tags.Select(t => t.Album));
        AlbumArtist = new("Album artist", tags.Select(t => t.AlbumArtist));
        Genre = new("Genre", tags.Select(t => t.Genre));
        Track = new("Track", tags.Select(t => Text(t.Track)), isNumber: true);
        Disc = new("Disc", tags.Select(t => Text(t.Disc)), isNumber: true);
        Year = new("Year", tags.Select(t => Text(t.Year)), isNumber: true);
        Heading = _count == 1 ? "Edit tags" : $"Edit tags of {_count:N0} songs";
        _picture = _oldPicture = picture;
        _pictureNote = _oldNote = _count > 1 ? "Each song keeps its own" : picture is null ? "No artwork" : "";
        FolderImage = folder is null ? null : FindFolderImage(folder);
        foreach (var f in Fields) f.PropertyChanged += (_, _) => Update();
        Update();

        static string Text(uint n) => n == 0 ? "" : n.ToString();
    }

    partial void OnNumberInOrderChanged(bool value) { Track.IsEnabled = !value; Update(); }

    private static string? FindFolderImage(string folder)
    {
        try
        {
            string[] names = ["cover", "folder", "front", "album"], types = [".jpg", ".jpeg", ".png"];
            return names.SelectMany(n => types.Select(t => Path.Combine(folder, n + t))).FirstOrDefault(File.Exists);
        }
        catch { return null; }
    }

    // ------------------------------------------------------------------ artwork

    /// <summary>Use an image (any kind Windows can read). Throws if it isn't one.</summary>
    public void SetArt(byte[] image)
    {
        var (bytes, shown) = PrepareImage(image);
        Art = new ArtChange(bytes);
        Picture = shown;
        PictureNote = $"New: {shown.PixelWidth} × {shown.PixelHeight}, {Math.Max(1, bytes.Length / 1024):N0} KB";
        ArtChanged();
    }

    public void RemoveArt() { Art = new ArtChange(null); Picture = null; PictureNote = "Will be taken out"; ArtChanged(); }
    public void KeepArt() { Art = null; Picture = _oldPicture; PictureNote = _oldNote; ArtChanged(); }

    private void ArtChanged() { OnPropertyChanged(nameof(IsArtChanged)); Update(); }

    /// <summary>
    /// Every song carries its own copy, so size matters: anything big, or not a jpeg or png, becomes a jpeg of at most
    /// 1200 pixels. A modest jpeg or png goes in untouched.
    /// </summary>
    public static (byte[] Bytes, BitmapSource Shown) PrepareImage(byte[] image)
    {
        const int maxPixels = 1200, maxBytes = 1_000_000;
        var decoder = BitmapDecoder.Create(new MemoryStream(image), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        BitmapSource frame = decoder.Frames[0];
        int size = Math.Max(frame.PixelWidth, frame.PixelHeight);
        if (decoder is JpegBitmapDecoder or PngBitmapDecoder && size <= maxPixels && image.Length <= maxBytes)
        {
            frame.Freeze();
            return (image, frame);
        }
        if (size > maxPixels) frame = new TransformedBitmap(frame, new ScaleTransform((double)maxPixels / size, (double)maxPixels / size));
        var jpeg = new JpegBitmapEncoder { QualityLevel = 90 };
        jpeg.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(frame, PixelFormats.Bgr24, null, 0)));
        using var m = new MemoryStream();
        jpeg.Save(m);
        var shown = BitmapFrame.Create(new MemoryStream(m.ToArray()), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        shown.Freeze();
        return (m.ToArray(), shown);
    }

    // ------------------------------------------------------------------ the result

    private void Update()
    {
        var changes = Fields.Where(f => f.IsChanged).Select(f => f.Label.ToLowerInvariant()).ToList();
        if (NumberInOrder) changes.Add("track numbers");
        if (Art is not null) changes.Add("artwork");
        bool valid = Fields.All(f => f.IsValid);
        CanSave = valid && changes.Count > 0;
        Summary = !valid ? "Track, disc and year are numbers" : changes.Count == 0 ? "Nothing changed yet" : "Changes " + string.Join(", ", changes);
    }

    /// <summary>What to write into song number <paramref name="index"/> of the list.</summary>
    public TagEdit EditFor(int index) => new()
    {
        Title = Title.Value, Artist = Artist.Value, Album = Album.Value, AlbumArtist = AlbumArtist.Value, Genre = Genre.Value,
        Track = NumberInOrder ? (uint)index + 1 : Track.Number, Disc = Disc.Number, Year = Year.Number, Art = Art,
    };
}
