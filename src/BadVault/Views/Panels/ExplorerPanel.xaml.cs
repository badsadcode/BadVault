using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using BadVault.ViewModels;

namespace BadVault.Views.Panels;

public partial class ExplorerPanel : PanelBase
{
    public ExplorerPanel() => InitializeComponent();

    private void OnTreeSelectionChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (Vm is { } vm) vm.SelectedNode = e.NewValue as FileNodeViewModel;
    }

    private void OnTreeClick(object sender, MouseButtonEventArgs e)
    {
        // Ignore clicks on the expander arrow; open files on a single click (like Obsidian).
        if (e.OriginalSource is DependencyObject d && FindAncestor<ToggleButton>(d) is not null) return;
        var item = FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject);
        if (item?.DataContext is FileNodeViewModel node) Vm?.OpenNodeCommand.Execute(node);
    }

    private void OnTreeKeyDown(object sender, KeyEventArgs e)
    {
        if (Vm is not { SelectedNode: { } node } vm) return;
        switch (e.Key)
        {
            case Key.Enter: vm.OpenNodeCommand.Execute(node); e.Handled = true; break;
            case Key.Delete: vm.DeleteCommand.Execute(node); e.Handled = true; break;
        }
    }

    private void OnCollapseAll(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm)
            foreach (var n in MainViewModel.AllNodes(vm.RootNodes)) n.IsExpanded = false;
    }
}
