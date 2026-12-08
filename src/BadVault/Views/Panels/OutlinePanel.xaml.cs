using System.Windows;
using System.Windows.Input;

namespace BadVault.Views.Panels;

public partial class OutlinePanel : PanelBase
{
    public OutlinePanel() => InitializeComponent();

    private void OnOutlineClick(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is Editor.OutlineItem item) Vm?.OpenOutlineItemCommand.Execute(item);
    }
}
