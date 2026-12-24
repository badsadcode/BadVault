namespace BadVault.Services;

/// <summary>Where a side panel lives.</summary>
public enum DockSide { Left, Right, Floating }

/// <summary>What gets saved in settings.json. Plain strings so old/new panel names never break loading.</summary>
public sealed class PanelLayoutState
{
    public Dictionary<string, string> Docks { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string? ActiveLeft { get; set; }
    public string? ActiveRight { get; set; }
    public bool LeftOpen { get; set; } = true;
    public bool RightOpen { get; set; } = true;
    /// <summary>Pop-out window bounds per panel: [left, top, width, height].</summary>
    public Dictionary<string, double[]> FloatingBounds { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Which side panel sits where, and which one is showing on each side. No WPF in here: the main window listens to
/// <see cref="Changed"/> and moves the actual controls around. Each side shows one panel at a time (picked from its
/// activity bar); a floating panel has its own window.
/// </summary>
public sealed class PanelLayout
{
    /// <summary>Every panel, in the order their icons appear on an activity bar.</summary>
    public static readonly string[] AllPanels = { "Explorer", "Search", "Tags", "Music", "Outline", "Links", "Video", "Sketch" };

    public static DockSide DefaultSide(string panel) => panel is "Sketch" or "Video" or "Outline" or "Links" ? DockSide.Right : DockSide.Left;

    private readonly Dictionary<string, DockSide> _docks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double[]> _floatingBounds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DockSide> _lastDocked = new(StringComparer.OrdinalIgnoreCase);

    public string? ActiveLeft { get; private set; }
    public string? ActiveRight { get; private set; }
    public bool LeftOpen { get; private set; } = true;
    public bool RightOpen { get; private set; } = true;

    /// <summary>Something moved, opened or closed.</summary>
    public event Action? Changed;

    /// <summary>A floating panel was asked for: bring its window to the front.</summary>
    public event Action<string>? FocusFloatingRequested;

    public PanelLayout()
    {
        foreach (var p in AllPanels) _docks[p] = DefaultSide(p);
        ActiveLeft = "Explorer";
        ActiveRight = "Outline";
    }

    public static bool IsKnown(string panel) => AllPanels.Contains(panel, StringComparer.OrdinalIgnoreCase);

    private static string Canonical(string panel) =>
        AllPanels.FirstOrDefault(p => p.Equals(panel, StringComparison.OrdinalIgnoreCase)) ?? panel;

    public DockSide SideOf(string panel) => _docks.TryGetValue(panel, out var s) ? s : DefaultSide(panel);

    /// <summary>The panels docked on a side (or floating), in activity-bar order.</summary>
    public IReadOnlyList<string> PanelsOn(DockSide side) => AllPanels.Where(p => _docks[p] == side).ToList();

    public string? ActiveOn(DockSide side) => side switch
    {
        DockSide.Left => ActiveLeft,
        DockSide.Right => ActiveRight,
        _ => null,
    };

    public bool IsOpen(DockSide side) => side switch
    {
        DockSide.Left => LeftOpen && ActiveLeft is not null,
        DockSide.Right => RightOpen && ActiveRight is not null,
        _ => false,
    };

    /// <summary>True if the panel can be seen right now (docked and showing, or floating).</summary>
    public bool IsVisible(string panel)
    {
        var side = SideOf(panel);
        return side == DockSide.Floating || (IsOpen(side) && string.Equals(ActiveOn(side), panel, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Make a panel visible wherever it lives.</summary>
    public void Show(string panel)
    {
        if (!IsKnown(panel)) return;
        panel = Canonical(panel);
        var side = SideOf(panel);
        if (side == DockSide.Floating) { FocusFloatingRequested?.Invoke(panel); return; }
        SetActive(side, panel);
        SetOpen(side, true);
        Changed?.Invoke();
    }

    /// <summary>Activity-bar click: show the panel, or close its side if it's already the one showing.</summary>
    public void Toggle(string panel)
    {
        if (!IsKnown(panel)) return;
        panel = Canonical(panel);
        var side = SideOf(panel);
        if (side != DockSide.Floating && IsOpen(side) && string.Equals(ActiveOn(side), panel, StringComparison.OrdinalIgnoreCase))
        {
            SetOpen(side, false);
            Changed?.Invoke();
            return;
        }
        Show(panel);
    }

    public void ToggleSide(DockSide side)
    {
        if (side == DockSide.Floating) return;
        bool open = !IsOpen(side);
        // Opening an empty side: nothing to show, so leave it closed.
        if (open && ActiveOn(side) is null)
        {
            var first = PanelsOn(side).FirstOrDefault();
            if (first is null) return;
            SetActive(side, first);
        }
        SetOpen(side, open);
        Changed?.Invoke();
    }

    public void SetSideOpen(DockSide side, bool open)
    {
        if (side == DockSide.Floating || IsOpen(side) == open) return;
        ToggleSide(side);
    }

    /// <summary>Dock a panel on a side (it becomes that side's active panel) or pop it out.</summary>
    public void Move(string panel, DockSide to)
    {
        if (!IsKnown(panel)) return;
        panel = Canonical(panel);
        var from = SideOf(panel);
        if (from == to)
        {
            Show(panel);
            return;
        }
        _docks[panel] = to;
        if (from != DockSide.Floating) _lastDocked[panel] = from;
        if (from != DockSide.Floating && string.Equals(ActiveOn(from), panel, StringComparison.OrdinalIgnoreCase))
        {
            // The side it left shows its next panel; with none left it just closes.
            SetActive(from, PanelsOn(from).FirstOrDefault());
        }
        if (to != DockSide.Floating)
        {
            SetActive(to, panel);
            SetOpen(to, true);
        }
        Changed?.Invoke();
    }

    /// <summary>Where a popped-out panel goes when its window is closed: the side it came from.</summary>
    public DockSide DockBackSide(string panel) =>
        _lastDocked.TryGetValue(panel, out var s) ? s : DefaultSide(panel);

    public double[]? FloatingBounds(string panel) =>
        _floatingBounds.TryGetValue(panel, out var b) && b.Length == 4 && b.All(double.IsFinite) && b[2] > 50 && b[3] > 50 ? b : null;

    public void RememberFloatingBounds(string panel, double left, double top, double width, double height)
    {
        if (new[] { left, top, width, height }.All(double.IsFinite)) _floatingBounds[Canonical(panel)] = new[] { left, top, width, height };
    }

    private void SetActive(DockSide side, string? panel)
    {
        if (side == DockSide.Left) ActiveLeft = panel;
        else if (side == DockSide.Right) ActiveRight = panel;
    }

    private void SetOpen(DockSide side, bool open)
    {
        if (side == DockSide.Left) LeftOpen = open;
        else if (side == DockSide.Right) RightOpen = open;
    }

    // ------------------------------------------------------------------ persistence

    public PanelLayoutState ToState() => new()
    {
        Docks = AllPanels.ToDictionary(p => p, p => _docks[p].ToString(), StringComparer.OrdinalIgnoreCase),
        ActiveLeft = ActiveLeft,
        ActiveRight = ActiveRight,
        LeftOpen = LeftOpen,
        RightOpen = RightOpen,
        FloatingBounds = new Dictionary<string, double[]>(_floatingBounds, StringComparer.OrdinalIgnoreCase),
    };

    /// <summary>Rebuild from saved state. Unknown panels and sides are ignored; anything inconsistent is repaired.</summary>
    public static PanelLayout FromState(PanelLayoutState? state)
    {
        var layout = new PanelLayout();
        if (state is null) return layout;
        foreach (var (panel, side) in state.Docks ?? new())
        {
            if (IsKnown(panel) && Enum.TryParse<DockSide>(side, ignoreCase: true, out var s) && Enum.IsDefined(s))
                layout._docks[Canonical(panel)] = s;
        }
        foreach (var (panel, b) in state.FloatingBounds ?? new())
            if (IsKnown(panel) && b is { Length: 4 }) layout._floatingBounds[Canonical(panel)] = b;
        layout.LeftOpen = state.LeftOpen;
        layout.RightOpen = state.RightOpen;
        layout.ActiveLeft = Pick(layout, DockSide.Left, state.ActiveLeft);
        layout.ActiveRight = Pick(layout, DockSide.Right, state.ActiveRight);
        return layout;

        static string? Pick(PanelLayout l, DockSide side, string? wanted)
        {
            var on = l.PanelsOn(side);
            return on.FirstOrDefault(p => p.Equals(wanted, StringComparison.OrdinalIgnoreCase)) ?? on.FirstOrDefault();
        }
    }

    /// <summary>Settings from before docking: one left sidebar with an active panel, a right Outline/Links panel.</summary>
    public static PanelLayoutState Migrate(string? activePanel, bool sidebarVisible, bool rightVisible, string? rightTab) => new()
    {
        ActiveLeft = activePanel,
        ActiveRight = rightTab,
        LeftOpen = sidebarVisible,
        RightOpen = rightVisible,
    };
}
