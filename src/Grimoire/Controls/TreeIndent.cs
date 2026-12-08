using System.Windows;
using System.Windows.Controls;

namespace Grimoire.Controls;

/// <summary>
/// Attached helper that indents a TreeViewItem's header Border by its depth.
/// Lets the selection highlight span the whole row (VS Code style) instead of
/// starting at the indented position like the stock TreeView.
/// </summary>
public static class TreeIndent
{
    private const double IndentPerLevel = 14;

    public static readonly DependencyProperty ItemProperty = DependencyProperty.RegisterAttached(
        "Item", typeof(TreeViewItem), typeof(TreeIndent), new PropertyMetadata(null, OnItemChanged));

    public static TreeViewItem? GetItem(DependencyObject d) => (TreeViewItem?)d.GetValue(ItemProperty);
    public static void SetItem(DependencyObject d, TreeViewItem? value) => d.SetValue(ItemProperty, value);

    private static void OnItemChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Border border || e.NewValue is not TreeViewItem item) return;
        void Apply()
        {
            int depth = 0;
            ItemsControl? parent = ItemsControl.ItemsControlFromItemContainer(item);
            while (parent is TreeViewItem tvi)
            {
                depth++;
                parent = ItemsControl.ItemsControlFromItemContainer(tvi);
            }
            border.Padding = new Thickness(4 + depth * IndentPerLevel, 3, 4, 3);
        }
        item.Loaded += (_, _) => Apply();
        Apply();
    }
}
