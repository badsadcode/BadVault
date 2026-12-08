using System.Windows;
using System.Windows.Input;
using BadVault.ViewModels;

namespace BadVault.Views;

/// <summary>The command palette popup. Closes when it loses focus, like VS Code.</summary>
public partial class CommandPaletteWindow : Window
{
    private readonly CommandPaletteViewModel _vm;
    private bool _closing;

    public CommandPaletteWindow(CommandPaletteViewModel vm, Window owner)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        Owner = owner;
        vm.Done += SafeClose;

        // Centre over the owner where it really is on screen. (Left/Top of a maximized
        // window are its restore bounds, and SystemParameters.WorkArea is always the
        // primary monitor, so neither works on a second screen.)
        var topLeft = OwnerTopLeft(owner);
        Left = topLeft.X + (owner.ActualWidth - Width) / 2;
        Top = topLeft.Y + 44;

        // Put the caret after a prefilled ">" only once the window is up: set in
        // Loaded, it ended up in front of it, so typing gave "theme>".
        ContentRendered += (_, _) =>
        {
            QueryBox.Focus();
            QueryBox.CaretIndex = QueryBox.Text.Length;
        };
        Deactivated += (_, _) => SafeClose();
        Closed += (_, _) => vm.Closed();   // undo a theme preview if nothing ran
        PreviewKeyDown += OnKey;
    }

    /// <summary>The owner's top-left corner in screen DIPs, correct for maximized windows on any monitor.</summary>
    private static Point OwnerTopLeft(Window owner)
    {
        if (PresentationSource.FromVisual(owner) is { CompositionTarget: { } target })
            return target.TransformFromDevice.Transform(owner.PointToScreen(new Point(0, 0)));
        return new Point(owner.Left, owner.Top);
    }

    private void SafeClose()
    {
        if (_closing) return;
        _closing = true;
        Close();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: SafeClose(); e.Handled = true; break;
            case Key.Down: _vm.Move(+1); List.ScrollIntoView(_vm.SelectedItem); e.Handled = true; break;
            case Key.Up: _vm.Move(-1); List.ScrollIntoView(_vm.SelectedItem); e.Handled = true; break;
            case Key.PageDown: _vm.Move(+10); List.ScrollIntoView(_vm.SelectedItem); e.Handled = true; break;
            case Key.PageUp: _vm.Move(-10); List.ScrollIntoView(_vm.SelectedItem); e.Handled = true; break;
            case Key.Enter: _vm.Run(null); e.Handled = true; break;
        }
    }

    private void OnListClick(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is PaletteItem item) _vm.Run(item);
    }
}
