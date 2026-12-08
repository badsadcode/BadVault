namespace BadVault.Views.Panels;

public partial class SearchPanel : PanelBase
{
    public SearchPanel() => InitializeComponent();

    /// <summary>Ctrl+Shift+F: put the caret in the box with the old query selected.</summary>
    public void FocusSearchBox()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }
}
