using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using ICSharpCode.AvalonEdit;

namespace Grimoire.Views;

/// <summary>
/// Find &amp; Replace for the active editor. A separate window rather than an overlay because the
/// markdown preview is a WebView2, which always draws on top of WPF content.
/// </summary>
public partial class FindReplaceWindow : Window
{
    private static FindReplaceWindow? _instance;
    private TextEditor _editor;

    private FindReplaceWindow(TextEditor editor)
    {
        InitializeComponent();
        _editor = editor;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Closed += (_, _) => _instance = null;
    }

    /// <summary>Shows the single instance, pointed at <paramref name="editor"/>, prefilled with the selection.</summary>
    public static void ShowFor(TextEditor editor, Window owner)
    {
        _instance ??= new FindReplaceWindow(editor) { Owner = owner };
        _instance._editor = editor;
        if (editor.SelectionLength is > 0 and < 200 && !editor.SelectedText.Contains('\n'))
            _instance.FindBox.Text = editor.SelectedText;

        // Top-right of the owner window, like an IDE.
        _instance.Left = owner.Left + owner.ActualWidth - _instance.Width - 40;
        _instance.Top = owner.Top + 90;
        _instance.Show();
        _instance.Activate();
        _instance.FindBox.Focus();
        _instance.FindBox.SelectAll();
    }

    private Regex? BuildRegex()
    {
        if (FindBox.Text.Length == 0) return null;
        string pattern = RegexToggle.IsChecked == true ? FindBox.Text : Regex.Escape(FindBox.Text);
        if (WordToggle.IsChecked == true) pattern = $@"\b{pattern}\b";
        try
        {
            return new Regex(pattern, (CaseToggle.IsChecked == true ? RegexOptions.None : RegexOptions.IgnoreCase) | RegexOptions.Multiline);
        }
        catch (ArgumentException ex)
        {
            StatusText.Text = "Invalid regex: " + ex.Message.Split('\n')[0];
            return null;
        }
    }

    private void OnFindChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        var rx = BuildRegex();
        StatusText.Text = rx is null ? "" : $"{rx.Matches(_editor.Text).Count} matches";
    }

    private bool FindNext()
    {
        var rx = BuildRegex();
        if (rx is null) return false;
        int start = _editor.SelectionStart + _editor.SelectionLength;
        var m = rx.Match(_editor.Text, Math.Min(start, _editor.Text.Length));
        if (!m.Success) m = rx.Match(_editor.Text); // wrap around
        if (!m.Success || m.Length == 0) { StatusText.Text = "No matches"; return false; }
        _editor.Select(m.Index, m.Length);
        var loc = _editor.Document.GetLocation(m.Index);
        _editor.ScrollTo(loc.Line, loc.Column);
        return true;
    }

    private void OnFindNext(object sender, RoutedEventArgs e) => FindNext();

    private void OnReplace(object sender, RoutedEventArgs e)
    {
        var rx = BuildRegex();
        if (rx is null) return;
        // Replace the current selection if it is a match, then move on.
        var m = rx.Match(_editor.SelectedText);
        if (_editor.SelectionLength > 0 && m.Success && m.Length == _editor.SelectionLength)
        {
            string replacement = RegexToggle.IsChecked == true ? m.Result(ReplaceBox.Text) : ReplaceBox.Text;
            _editor.Document.Replace(_editor.SelectionStart, _editor.SelectionLength, replacement);
        }
        FindNext();
    }

    private void OnReplaceAll(object sender, RoutedEventArgs e)
    {
        var rx = BuildRegex();
        if (rx is null) return;
        int count = rx.Matches(_editor.Text).Count;
        if (count == 0) { StatusText.Text = "No matches"; return; }
        string replacement = RegexToggle.IsChecked == true ? ReplaceBox.Text : ReplaceBox.Text.Replace("$", "$$");
        string result = rx.Replace(_editor.Text, replacement);
        // One undoable step.
        _editor.Document.Replace(0, _editor.Document.TextLength, result);
        StatusText.Text = $"Replaced {count}";
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
