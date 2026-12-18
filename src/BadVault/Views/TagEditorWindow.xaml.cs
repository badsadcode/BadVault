using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using BadVault.ViewModels;
using Microsoft.Win32;

namespace BadVault.Views;

/// <summary>The tag editor. It only collects changes; <see cref="MusicViewModel.EditTagsAsync"/> writes them.</summary>
public partial class TagEditorWindow : Window
{
    private readonly TagEditorViewModel _vm;

    public TagEditorWindow(TagEditorViewModel vm)
    {
        InitializeComponent();
        DataContext = _vm = vm;
        Loaded += (_, _) => Boxes.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    /// <summary>Show the editor. True if the user pressed Save.</summary>
    public static bool Edit(TagEditorViewModel vm)
    {
        var owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current.MainWindow;
        return new TagEditorWindow(vm) { Owner = owner }.ShowDialog() == true;
    }

    private void OnSave(object sender, RoutedEventArgs e) => DialogResult = true;
    private void OnDrag(object sender, MouseButtonEventArgs e) { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); }

    // ------------------------------------------------------------------ artwork

    private void OnChooseArt(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "Choose artwork", Filter = "Images|*.jpg;*.jpeg;*.png;*.webp;*.bmp;*.gif;*.tif;*.tiff|All files|*.*" };
        if (dlg.ShowDialog(this) == true) UseFile(dlg.FileName);
    }

    private void OnFolderArt(object sender, RoutedEventArgs e) { if (_vm.FolderImage is { } f) UseFile(f); }
    private void OnRemoveArt(object sender, RoutedEventArgs e) => _vm.RemoveArt();
    private void OnKeepArt(object sender, RoutedEventArgs e) => _vm.KeepArt();
    private void OnPasteArt(object sender, RoutedEventArgs e) { if (!Paste()) _vm.PictureNote = "No image on the clipboard"; }

    private void UseFile(string file) => Try(() => _vm.SetArt(File.ReadAllBytes(file)));

    private void Try(Action use)
    {
        try { use(); }
        catch (Exception) { _vm.PictureNote = "That isn't an image Windows can read"; }
    }

    private bool Paste()
    {
        try
        {
            if (Clipboard.ContainsFileDropList() && Clipboard.GetFileDropList() is { Count: > 0 } files) { UseFile(files[0]!); return true; }
            if (Clipboard.GetImage() is not { } image) return false;
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            using var m = new MemoryStream();
            png.Save(m);
            Try(() => _vm.SetArt(m.ToArray()));
            return true;
        }
        catch { return false; } // the clipboard is busy now and then
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // In a text box Ctrl+V is for text, unless there is none to paste.
        if (e.Key != Key.V || Keyboard.Modifiers != ModifierKeys.Control || (e.OriginalSource is TextBox && Clipboard.ContainsText())) return;
        e.Handled = Paste();
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files) return;
        e.Handled = true;
        UseFile(files[0]);
    }
}
