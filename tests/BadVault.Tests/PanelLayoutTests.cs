using System.Text.Json;
using BadVault.Services;
using Xunit;

namespace BadVault.Tests;

public class PanelLayoutTests
{
    [Fact]
    public void Defaults_put_outline_and_links_on_the_right()
    {
        var l = new PanelLayout();
        Assert.Equal(new[] { "Explorer", "Search", "Tags", "Music" }, l.PanelsOn(DockSide.Left));
        Assert.Equal(new[] { "Outline", "Links", "Video", "Sketch" }, l.PanelsOn(DockSide.Right));
        Assert.Equal("Explorer", l.ActiveLeft);
        Assert.Equal("Outline", l.ActiveRight);
    }

    [Fact]
    public void Moving_right_makes_it_the_right_sides_panel_and_the_left_falls_back()
    {
        var l = new PanelLayout();
        l.Show("Music");
        l.Move("Music", DockSide.Right);
        Assert.Equal(DockSide.Right, l.SideOf("Music"));
        Assert.Equal("Music", l.ActiveRight);
        Assert.Equal("Explorer", l.ActiveLeft); // first panel left on that side
        Assert.True(l.IsVisible("Music"));
        Assert.Contains("Music", l.PanelsOn(DockSide.Right));
    }

    [Fact]
    public void Moving_the_last_panel_off_a_side_leaves_it_closed()
    {
        var l = new PanelLayout();
        foreach (var panel in l.PanelsOn(DockSide.Right)) l.Move(panel, DockSide.Left);
        Assert.Empty(l.PanelsOn(DockSide.Right));
        Assert.Null(l.ActiveRight);
        Assert.False(l.IsOpen(DockSide.Right));
        l.ToggleSide(DockSide.Right); // nothing to show: stays closed
        Assert.False(l.IsOpen(DockSide.Right));
    }

    [Fact]
    public void Toggle_closes_the_side_when_the_panel_is_already_showing()
    {
        var l = new PanelLayout();
        l.Toggle("Explorer");
        Assert.False(l.IsOpen(DockSide.Left));
        l.Toggle("Explorer");
        Assert.True(l.IsOpen(DockSide.Left));
        l.Toggle("Tags");
        Assert.Equal("Tags", l.ActiveLeft);
        Assert.True(l.IsOpen(DockSide.Left));
    }

    [Fact]
    public void Pop_out_and_close_goes_back_where_it_came_from()
    {
        var l = new PanelLayout();
        l.Move("Music", DockSide.Right);
        l.Move("Music", DockSide.Floating);
        Assert.Equal(DockSide.Floating, l.SideOf("Music"));
        Assert.True(l.IsVisible("Music"));
        Assert.NotEqual("Music", l.ActiveRight);
        Assert.Equal(DockSide.Right, l.DockBackSide("Music"));
        Assert.Equal(DockSide.Left, l.DockBackSide("Explorer"));
    }

    [Fact]
    public void Showing_a_floating_panel_asks_for_its_window()
    {
        var l = new PanelLayout();
        l.Move("Music", DockSide.Floating);
        string? asked = null;
        l.FocusFloatingRequested += id => asked = id;
        l.Show("music");
        Assert.Equal("Music", asked);
    }

    [Fact]
    public void Changed_fires_on_every_change()
    {
        var l = new PanelLayout();
        int n = 0;
        l.Changed += () => n++;
        l.Show("Tags");
        l.Move("Tags", DockSide.Right);
        l.ToggleSide(DockSide.Left);
        Assert.Equal(3, n);
    }

    [Fact]
    public void State_round_trips_through_json()
    {
        var l = new PanelLayout();
        l.Move("Music", DockSide.Right);
        l.Move("Search", DockSide.Floating);
        l.RememberFloatingBounds("Search", 100, 120, 340, 600);
        l.ToggleSide(DockSide.Left);

        string json = JsonSerializer.Serialize(l.ToState());
        var back = PanelLayout.FromState(JsonSerializer.Deserialize<PanelLayoutState>(json));

        Assert.Equal(DockSide.Right, back.SideOf("Music"));
        Assert.Equal(DockSide.Floating, back.SideOf("Search"));
        Assert.Equal("Music", back.ActiveRight);
        Assert.False(back.LeftOpen);
        Assert.Equal(new double[] { 100, 120, 340, 600 }, back.FloatingBounds("Search"));
    }

    [Fact]
    public void Junk_in_settings_is_ignored()
    {
        var state = new PanelLayoutState
        {
            Docks = new() { ["Music"] = "Ceiling", ["Teleporter"] = "Left", ["links"] = "left" },
            ActiveLeft = "Nope",
            ActiveRight = "Outline",
            FloatingBounds = new() { ["Music"] = new double[] { double.NaN, 0, 300, 300 } },
        };
        var l = PanelLayout.FromState(state);
        Assert.Equal(DockSide.Left, l.SideOf("Music"));        // unknown side: default
        Assert.Equal(DockSide.Left, l.SideOf("Links"));        // case-insensitive
        Assert.Equal("Explorer", l.ActiveLeft);                // unknown active: first on that side
        Assert.Null(l.FloatingBounds("Music"));                // NaN bounds are not used
        Assert.Equal(PanelLayout.AllPanels.Length, l.PanelsOn(DockSide.Left).Count + l.PanelsOn(DockSide.Right).Count);
    }

    [Fact]
    public void Old_settings_migrate()
    {
        var l = PanelLayout.FromState(PanelLayout.Migrate("Music", sidebarVisible: false, rightVisible: true, rightTab: null));
        Assert.Equal("Music", l.ActiveLeft);
        Assert.False(l.IsOpen(DockSide.Left));
        Assert.True(l.IsOpen(DockSide.Right));
        Assert.Equal("Outline", l.ActiveRight);
    }
}
