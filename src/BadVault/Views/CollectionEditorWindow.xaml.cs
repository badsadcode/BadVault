using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using BadVault.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BadVault.Views;

public sealed record Choice<T>(T Value, string Label);

/// <summary>One rule being edited.</summary>
public sealed partial class RuleEditor : ObservableObject
{
    private static readonly Choice<RuleField>[] AllFields =
    [
        new(RuleField.Rating, "Rating"), new(RuleField.Plays, "Times played"), new(RuleField.LastPlayed, "Last played"),
        new(RuleField.Date, "Song's date"), new(RuleField.Length, "Length"), new(RuleField.Title, "Title"),
        new(RuleField.Artist, "Artist"), new(RuleField.Album, "Album"), new(RuleField.Genre, "Genre"), new(RuleField.Folder, "Folder"),
    ];

    private static string Words(RuleOp op) => op switch
    {
        RuleOp.AtLeast => "is at least",
        RuleOp.AtMost => "is at most",
        RuleOp.Exactly => "is exactly",
        RuleOp.InLast => "in the last",
        RuleOp.NotInLast => "not in the last",
        RuleOp.Contains => "contains",
        RuleOp.NotContains => "doesn't contain",
        _ => "is",
    };

    private readonly Action _changed;

    public Choice<RuleField>[] Fields => AllFields;
    [ObservableProperty] private Choice<RuleField> _field;
    [ObservableProperty] private Choice<RuleOp>[] _ops;
    [ObservableProperty] private Choice<RuleOp>? _op;
    [ObservableProperty] private string _value;

    private bool IsText => SmartRule.OpsFor(Field.Value) == SmartRule.TextOps;

    public string Unit => Field.Value switch
    {
        RuleField.Rating => "stars",
        RuleField.Plays => "times",
        RuleField.LastPlayed or RuleField.Date => "days",
        RuleField.Length => "minutes",
        _ => "",
    };

    public RuleEditor(SmartRule rule, Action changed)
    {
        _changed = changed;
        _field = AllFields.First(f => f.Value == rule.Field);
        _ops = OpsOf(rule.Field);
        _op = _ops.FirstOrDefault(o => o.Value == rule.Op) ?? _ops[0];
        _value = IsText ? rule.Text : rule.Number.ToString(CultureInfo.CurrentCulture);
    }

    private static Choice<RuleOp>[] OpsOf(RuleField f) => SmartRule.OpsFor(f).Select(o => new Choice<RuleOp>(o, Words(o))).ToArray();

    partial void OnFieldChanged(Choice<RuleField>? oldValue, Choice<RuleField> newValue)
    {
        bool sameKind = oldValue is not null && SmartRule.OpsFor(oldValue.Value) == SmartRule.OpsFor(newValue.Value);
        if (!sameKind)
        {
            Ops = OpsOf(newValue.Value);
            Op = Ops[0];
            Value = newValue.Value switch { RuleField.LastPlayed or RuleField.Date => "30", RuleField.Rating => "4", RuleField.Plays => "1", RuleField.Length => "3", _ => "" };
        }
        OnPropertyChanged(nameof(Unit));
        _changed();
    }

    partial void OnOpChanged(Choice<RuleOp>? value) => _changed();
    partial void OnValueChanged(string value) => _changed();

    /// <summary>Null while the number isn't one.</summary>
    public SmartRule? Build()
    {
        if (Op is null) return null;
        if (IsText) return new SmartRule(Field.Value, Op.Value, Text: Value.Trim());
        return TryNumber(Value, out double n) ? new SmartRule(Field.Value, Op.Value, n) : null;
    }

    /// <summary>Comma or point, whatever the keyboard has.</summary>
    internal static bool TryNumber(string text, out double n)
        => double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out n) && n <= 100_000;
}

/// <summary>A smart collection being edited, with a live count of what it would hold.</summary>
public sealed partial class CollectionEditor : ObservableObject
{
    private const string All = "all", Any = "any";
    private sealed record OrderKind(SongSort Sort, bool Reversed);

    private static readonly Choice<object>[] AllOrders =
    [
        new(new OrderKind(SongSort.File, false), "Library order"),
        new(new OrderKind(SongSort.Rating, false), "Highest rated first"),
        new(new OrderKind(SongSort.Plays, false), "Most played first"),
        new(new OrderKind(SongSort.Plays, true), "Least played first"),
        new(new OrderKind(SongSort.LastPlayed, false), "Recently played first"),
        new(new OrderKind(SongSort.LastPlayed, true), "Longest not played first"),
        new(new OrderKind(SongSort.Date, false), "Newest first"),
        new(new OrderKind(SongSort.Date, true), "Oldest first"),
        new(new OrderKind(SongSort.Title, false), "Title"),
        new(new OrderKind(SongSort.Artist, false), "Artist"),
        new(new OrderKind(SongSort.Length, false), "Longest first"),
        new(new OrderKind(SongSort.Length, true), "Shortest first"),
    ];

    private readonly Func<SmartCollection, int> _count;

    public string Title { get; }
    public string[] Joins { get; } = [All, Any];
    public Choice<object>[] Orders => AllOrders;
    public ObservableCollection<RuleEditor> Rules { get; } = new();

    [ObservableProperty] private string _name;
    [ObservableProperty] private string _join;
    [ObservableProperty] private Choice<object> _order;
    [ObservableProperty] private string _limit;
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private bool _isValid;

    public CollectionEditor(SmartCollection c, bool isNew, Func<SmartCollection, int> count)
    {
        _count = count;
        Title = isNew ? "New smart collection" : "Edit smart collection";
        _name = c.Name;
        _join = c.MatchAny ? Any : All;
        _order = AllOrders.FirstOrDefault(o => Equals(o.Value, new OrderKind(c.Sort, c.Reversed))) ?? AllOrders.First(o => ((OrderKind)o.Value).Sort == c.Sort);
        _limit = c.Limit > 0 ? c.Limit.ToString() : "";
        foreach (var r in c.Rules) Rules.Add(new RuleEditor(r, Update));
        Rules.CollectionChanged += (_, _) => Update();
        Update();
    }

    public void AddRule() => Rules.Add(new RuleEditor(new SmartRule(RuleField.Rating, RuleOp.AtLeast, 4), Update));

    partial void OnNameChanged(string value) => Update();
    partial void OnJoinChanged(string value) => Update();
    partial void OnOrderChanged(Choice<object> value) => Update();
    partial void OnLimitChanged(string value) => Update();

    /// <summary>Null while something isn't filled in right.</summary>
    public SmartCollection? Build()
    {
        var rules = Rules.Select(r => r.Build()).ToList();
        int limit = 0;
        if (rules.Contains(null) || (Limit.Trim().Length > 0 && !(int.TryParse(Limit.Trim(), out limit) && limit > 0)) || Order?.Value is not OrderKind order) return null;
        return new SmartCollection(Name.Trim(), rules.OfType<SmartRule>().ToList()) { MatchAny = Join == Any, Sort = order.Sort, Reversed = order.Reversed, Limit = limit };
    }

    private void Update()
    {
        var c = Build();
        IsValid = c is not null && c.Name.Length > 0;
        Summary = c is null ? "Check the numbers" : _count(c) is 1 ? "1 song right now" : $"{_count(c):N0} songs right now";
    }
}

/// <summary>Edits a smart collection's name, rules, order and size.</summary>
public partial class CollectionEditorWindow : Window
{
    public CollectionEditor Editor { get; }

    public CollectionEditorWindow(CollectionEditor editor)
    {
        InitializeComponent();
        DataContext = Editor = editor;
        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
    }

    /// <summary>Show the editor. Null if cancelled.</summary>
    public static SmartCollection? Edit(SmartCollection collection, bool isNew, Func<SmartCollection, int> count)
    {
        var owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current.MainWindow;
        var window = new CollectionEditorWindow(new CollectionEditor(collection, isNew, count)) { Owner = owner };
        return window.ShowDialog() == true ? window.Editor.Build() : null;
    }

    private void OnAddRule(object sender, RoutedEventArgs e) => Editor.AddRule();
    private void OnRemoveRule(object sender, RoutedEventArgs e) { if ((sender as FrameworkElement)?.DataContext is RuleEditor r) Editor.Rules.Remove(r); }
    private void OnSave(object sender, RoutedEventArgs e) => DialogResult = true;
    private void OnDrag(object sender, MouseButtonEventArgs e) { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); }
}
