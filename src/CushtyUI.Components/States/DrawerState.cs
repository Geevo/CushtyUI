namespace CushtyUI;

/// <summary>
/// App-owned state of a <c>Drawer</c>, a navigation panel beside the page that closes and opens again: keep one per
/// drawer and pass it on every render. In a wide window the drawer sits beside the page, which widens as it closes;
/// in one narrower than <see cref="OverlayBelow"/> it starts closed and opens over the page, with a shade behind it.
/// The wide window's choice is kept while the window is narrow, and comes back when it is wide again.
/// </summary>
public sealed class DrawerState
{
    // How far past its own width a closed drawer goes, so its shadow and glass rim go with it.
    private const float OffEdge = 32;

    private bool _docked;
    private bool _overOpen;

    /// <summary>
    /// <paramref name="width"/> is the drawer's, in logical px; in a window narrower than
    /// <paramref name="overlayBelow"/> it opens over the page (0: never). <paramref name="open"/> is whether it starts
    /// open beside the page.
    /// </summary>
    public DrawerState(float width = 260, float overlayBelow = 0, bool open = true)
    {
        Width = MathF.Max(0, width);
        OverlayBelow = MathF.Max(0, overlayBelow);
        _docked = open;
        Layout = new Sides(this);
    }

    /// <summary>The drawer's width, in logical px.</summary>
    public float Width { get; }

    /// <summary>The window width under which the drawer opens over the page rather than beside it.</summary>
    public float OverlayBelow { get; }

    /// <summary>
    /// Whether the drawer is over the page rather than beside it: the window was narrower than
    /// <see cref="OverlayBelow"/> at the last render.
    /// </summary>
    public bool Overlay { get; private set; }

    /// <summary>
    /// Whether the drawer shows. Set it to open or close it: beside the page, the choice is kept while the window is
    /// narrow; over the page, it closes again when the window widens.
    /// </summary>
    public bool Open
    {
        get => Overlay ? _overOpen : _docked;
        set
        {
            if (value == Open)
            {
                return;
            }

            if (Overlay)
            {
                _overOpen = value;
            }
            else
            {
                _docked = value;
            }

            Layout.Moved();
        }
    }

    /// <summary>Opens the drawer if it is closed, closes it if it is open.</summary>
    public void Toggle() => Open = !Open;

    internal Sides Layout { get; }

    // The drawer's render says whether the window is narrow; leaving the narrow window closes what was open over it.
    internal void SetOverlay(bool overlay)
    {
        if (overlay == Overlay)
        {
            return;
        }

        Overlay = overlay;
        _overOpen = false;
        Layout.Moved();
    }

    // Beside the page: the drawer, then the page in the rest, the drawer slid past the start when closed. Over it: the
    // page across the whole room, the shade over it, and the drawer over both.
    internal sealed class Sides(DrawerState drawer) : LayoutState
    {
        public void Moved() => Changed();

        protected override void OnLayout()
        {
            float width = MathF.Min(drawer.Width, Room.X);
            float hidden = -(width + OffEdge);
            if (drawer.Overlay)
            {
                Put(0, 0, Room.X);
                Put(1, 0, Room.X);
                Put(2, drawer.Open ? 0 : hidden, width);
                return;
            }

            float shown = drawer.Open ? width : 0;
            Put(0, drawer.Open ? 0 : hidden, width);
            Put(1, shown, MathF.Max(0, Room.X - shown));
        }

        // The page put after the drawer rather than in it is laid out as if the drawer were the whole window.
        protected override string? Lacks =>
            Count < 2 ? "a page: it holds its panel alone, and lays out the page as its second child" : null;

        private void Put(int child, float x, float width)
        {
            if (child < Count)
            {
                Place(child, x, 0, width, Room.Y);
            }
        }
    }
}
