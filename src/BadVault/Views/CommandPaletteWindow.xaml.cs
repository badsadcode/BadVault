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

        Left = owner.Left + (owner.ActualWidth - Width) / 2;
        Top = owner.Top + 44;
        if (owner.WindowState == WindowState.Maximized)
        {
            // Left/Top of a maximized window are its restore bounds; centre on the screen work area instead.
            Left = (SystemParameters.WorkArea.Width - Width) / 2 + SystemParameters.WorkArea.Left;
            Top = SystemParameters.WorkArea.Top + 44;
        }

        Loaded += (_, _) =>
        {
            QueryBox.Focus();
            QueryBox.CaretIndex = QueryBox.Text.Length;
        };
        Deactivated += (_, _) => SafeClose();
        PreviewKeyDown += OnKey;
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
