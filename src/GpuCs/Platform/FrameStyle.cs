using System.Globalization;
using GpuCs.UI;

namespace GpuCs.Platform;

/// <summary>One layer of a window's shadow, as CSS's box-shadow has it: an offset, a blur (as a standard deviation), a
/// spread and the alpha of <see cref="FrameStyle.ShadowColor"/>.</summary>
public readonly record struct FrameShadow(float X, float Y, float Sigma, float Spread, float Alpha);

/// <summary>Which edge of a window a press resizes it from.</summary>
public enum FrameEdge : byte { None, TopLeft, Top, TopRight, Right, BottomRight, Bottom, BottomLeft, Left }

/// <summary>
/// How a window that draws its own frame (<see cref="WindowFrame.Custom"/>) looks and is taken round its edge, copied
/// from the desktop's own windows so it sits among them as one of theirs: its shadow, active and inactive, its
/// corners, its outline and how far outside its edge a press resizes it. <see cref="Current"/> is the desktop's.
/// </summary>
public sealed class FrameStyle
{
    /// <summary>"breeze", "adwaita" or "windows".</summary>
    public required string Name { get; init; }

    /// <summary>Radius of the window's top and bottom corners, logical px, while it floats (square when maximised or tiled).</summary>
    public float TopCorner { get; init; }
    public float BottomCorner { get; init; }

    /// <summary>Breeze rounds its radius to whole device pixels (KDecoration3::snapToPixelGrid).</summary>
    public bool SnapCorner { get; init; }

    /// <summary>Added to the window's top radius for the shadow's: Breeze casts it with half a pixel more.</summary>
    public float ShadowCornerExtra { get; init; }

    /// <summary>CSS's box-shadow: a shadow's radius grows with its spread. Breeze's doesn't.</summary>
    public bool ShadowCornerGrows { get; init; }

    public ColorF ShadowColor { get; init; } = ColorF.Black;

    /// <summary>The shadow's layers while the window is active and while it isn't, as many of each.</summary>
    public required FrameShadow[] Active { get; init; }
    public required FrameShadow[] Inactive { get; init; }

    /// <summary>Seconds the shadow takes to change when the window gains or loses focus.</summary>
    public double FadeSeconds { get; init; }

    /// <summary>Breeze's curve (OutCubic gaining focus, InCubic losing it, on one progress) or CSS's ease-out.</summary>
    public bool CssEaseOut { get; init; }

    /// <summary>
    /// Breeze: a line just outside the window, the window's background mixed this far towards its text (kdeglobals'
    /// frameContrast), one device pixel or one logical pixel, whichever is wider. 0 for none.
    /// </summary>
    public float OutlineContrast { get; init; }

    /// <summary>Adwaita: a 1 px line just inside the window's edge, drawn over what the app draws (transparent for none).</summary>
    public ColorF InnerOutline { get; init; }

    /// <summary>How far outside the window's edge a press resizes it, logical px. Inside it, none does.</summary>
    public float ResizeOutside { get; init; }

    /// <summary>
    /// How far along an edge from a corner a press resizes from the corner, measured from the window's corner;
    /// <see cref="CornerFromTop"/> down the sides from the top (Breeze reaches further there, past its title bar's top
    /// padding).
    /// </summary>
    public float CornerAlong { get; init; }
    public float CornerFromTop { get; init; }

    /// <summary>
    /// GTK 4: a corner nearer the bottom or right edge starts strictly more than <see cref="CornerAlong"/> from it
    /// (gtkwindow.c get_edge_for_coordinates, <c>y &gt; bottom - size</c>), one pixel later than Breeze's.
    /// </summary>
    public bool FarCornersExclusive { get; init; }

    /// <summary>Adwaita: a press inside the window's box but outside its rounded corner resizes from that corner.</summary>
    public bool ResizeInCorners { get; init; }

    /// <summary>Logical px of surface round the window on each side, what the shadow reaches (at least <see cref="ResizeOutside"/>).</summary>
    public required int Margin { get; init; }

    /// <summary>Height of the title bar, logical px: Breeze's from the title font and button size, libadwaita's header bar's 47.</summary>
    public float TitleBarHeight { get; init; } = 36;

    /// <summary>The caption buttons at the start of the title bar and at its end, in order, as the desktop lays them out.</summary>
    public WindowPart[] ButtonsStart { get; init; } = [];
    public WindowPart[] ButtonsEnd { get; init; } = [WindowPart.Minimize, WindowPart.Maximize, WindowPart.Close];

    /// <summary>A caption button's box, logical px, square unless <see cref="ButtonWidth"/> says otherwise: what takes the click.</summary>
    public float ButtonSize { get; init; } = 34;

    /// <summary>A caption button's width where it isn't <see cref="ButtonSize"/> (Windows' are wider than they are high); 0 for square.</summary>
    public float ButtonWidth { get; init; }

    /// <summary>The caption button's width, logical px.</summary>
    public float ButtonBoxWidth => ButtonWidth > 0 ? ButtonWidth : ButtonSize;

    /// <summary>Between two caption buttons, logical px.</summary>
    public float ButtonGap { get; init; }

    /// <summary>From the window's side to the outermost caption button, and from the bar's top to the buttons, logical px.</summary>
    public float ButtonSidePad { get; init; }
    public float ButtonTopPad { get; init; }

    /// <summary>
    /// Breeze: the close button's red (the colour scheme's inactive header ForegroundNegative, as KWin's decoration
    /// palette takes it), lightened 150% under the pointer and darkened 200% while pressed as QColor does.
    /// </summary>
    public ColorF CloseColor { get; init; }

    /// <summary>Breeze's OutlineCloseButton: the close button sits on its red circle even when the pointer isn't on it.</summary>
    public bool CloseAlwaysRed { get; init; }

    /// <summary>
    /// The desktop's button layout in GTK's form (<c>org.gnome.desktop.wm.preferences button-layout</c>, e.g.
    /// <c>appmenu:minimize,maximize,close</c>), which the host reads from the settings portal before the first window
    /// opens, as GTK does in a sandbox. Used by the Adwaita style; null to read GTK's settings.ini or take GNOME's default.
    /// </summary>
    public static string? GtkButtonLayout
    {
        get => s_gtkLayout;
        set { s_gtkLayout = value; if (s_current?.Name == "adwaita") s_current = null; }
    }
    private static string? s_gtkLayout;

    /// <summary>The desktop's style: Windows' on Windows, Breeze from the user's KDE settings under Plasma, Adwaita
    /// elsewhere, or as GPUCS_FRAME_STYLE (breeze, adwaita, windows) says.</summary>
    public static FrameStyle Current => s_current ??= Detect(
        Environment.GetEnvironmentVariable("GPUCS_FRAME_STYLE") ?? (OperatingSystem.IsWindows() ? "windows" : null),
        Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP"));
    private static FrameStyle? s_current;

    internal static FrameStyle Detect(string? forced, string? desktop)
    {
        if (string.Equals(forced, "breeze", StringComparison.OrdinalIgnoreCase)) return Breeze(KdeConfigDirs());
        if (string.Equals(forced, "windows", StringComparison.OrdinalIgnoreCase)) return Windows;
        if (!string.Equals(forced, "adwaita", StringComparison.OrdinalIgnoreCase)
            && desktop != null && desktop.Split(':').Contains("KDE", StringComparer.OrdinalIgnoreCase)) return Breeze(KdeConfigDirs());
        string? layout = s_gtkLayout ?? ReadIni(KdeConfigDirs(), "gtk-4.0/settings.ini", "Settings").GetValueOrDefault("gtk-decoration-layout");
        return layout == null ? Adwaita : WithGtkLayout(Adwaita, layout);
    }

    // The style with its buttons laid out as GTK's "start:end" layout says.
    internal static FrameStyle WithGtkLayout(FrameStyle style, string layout)
    {
        var (start, end) = ParseGtkLayout(layout);
        return new FrameStyle
        {
            Name = style.Name, TopCorner = style.TopCorner, BottomCorner = style.BottomCorner, ShadowCornerGrows = style.ShadowCornerGrows,
            Active = style.Active, Inactive = style.Inactive, FadeSeconds = style.FadeSeconds, CssEaseOut = style.CssEaseOut,
            InnerOutline = style.InnerOutline, ResizeOutside = style.ResizeOutside, CornerAlong = style.CornerAlong,
            CornerFromTop = style.CornerFromTop, FarCornersExclusive = style.FarCornersExclusive, ResizeInCorners = style.ResizeInCorners,
            Margin = style.Margin, TitleBarHeight = style.TitleBarHeight, ButtonSize = style.ButtonSize, ButtonGap = style.ButtonGap,
            ButtonSidePad = style.ButtonSidePad, ButtonTopPad = style.ButtonTopPad, ButtonsStart = start, ButtonsEnd = end,
        };
    }

    /// <summary>GTK's decoration layout, "minimize,maximize:close": the buttons before the colon go at the start.</summary>
    internal static (WindowPart[] Start, WindowPart[] End) ParseGtkLayout(string layout)
    {
        int colon = layout.IndexOf(':');
        string start = colon < 0 ? layout : layout[..colon], end = colon < 0 ? "" : layout[(colon + 1)..];
        static WindowPart[] Parts(string side)
        {
            var parts = new List<WindowPart>();
            foreach (string name in side.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                WindowPart part = name switch { "minimize" => WindowPart.Minimize, "maximize" => WindowPart.Maximize, "close" => WindowPart.Close, _ => WindowPart.None };
                if (part != WindowPart.None && !parts.Contains(part)) parts.Add(part);
            }
            return [.. parts];
        }
        return (Parts(start), Parts(end));
    }

    /// <summary>KWin's ButtonsOnLeft and ButtonsOnRight, a letter a button: I minimise, A maximise, X close.</summary>
    internal static (WindowPart[] Start, WindowPart[] End) ParseKWinButtons(string left, string right)
    {
        static WindowPart[] Parts(string side)
        {
            var parts = new List<WindowPart>();
            foreach (char c in side)
            {
                WindowPart part = c switch { 'I' => WindowPart.Minimize, 'A' => WindowPart.Maximize, 'X' => WindowPart.Close, _ => WindowPart.None };
                if (part != WindowPart.None && !parts.Contains(part)) parts.Add(part);
            }
            return [.. parts];
        }
        return (Parts(left), Parts(right));
    }

    /// <summary>The corner radius as drawn at <paramref name="scale"/>.</summary>
    public float CornerAt(float radius, float scale) => SnapCorner && scale > 0 ? MathF.Round(radius * scale) / scale : radius;

    /// <summary>Breeze's outline width at <paramref name="scale"/>: one device pixel or one logical pixel snapped to the grid.</summary>
    public static float OutlineWidth(float scale) => scale <= 0 ? 1 : MathF.Max(1, MathF.Round(scale)) / scale;

    /// <summary>
    /// libadwaita 1.9's client-side frame, as GTK 4 draws it on any compositor (libadwaita's base.css, window.csd):
    /// box-shadow 0 0 14px 5px rgb(0 0 0/15%), 0 0 5px 2px rgb(0 0 0/10%), 0 0 0 1px rgb(0 0 0/5%) active, and
    /// 0 0 14px 5px transparent, 0 0 10px 5px rgb(0 0 0/8%), 0 0 0 1px rgb(0 0 0/5%) in :backdrop, over a 200 ms
    /// ease-out; a 15 px radius (--window-radius); outline 1px solid rgb(255 255 255/7%) at offset -1px. GTK 4 takes
    /// a CSS blur as twice the standard deviation (gtkcssshadowvalue.c) and makes the surface as wide as the widest
    /// shadow's clip, ceil(floor(7 x 1.88 x 1.5 + 0.5) + 5) = 25 (get_shadow_width). The edge is taken from 12 px
    /// outside (RESIZE_HANDLE_SIZE), a corner from max(24, radius) along each edge (RESIZE_HANDLE_CORNER_SIZE), and
    /// the curve cut from a rounded corner is that corner's (gtkwindow.c get_edge_for_coordinates).
    /// </summary>
    public static FrameStyle Adwaita { get; } = new()
    {
        Name = "adwaita",
        TopCorner = 15,
        BottomCorner = 15,
        ShadowCornerGrows = true,
        Active = [new(0, 0, 7, 5, 0.15f), new(0, 0, 2.5f, 2, 0.10f), new(0, 0, 0, 1, 0.05f)],
        Inactive = [new(0, 0, 7, 5, 0), new(0, 0, 5, 5, 0.08f), new(0, 0, 0, 1, 0.05f)],
        FadeSeconds = 0.2,
        CssEaseOut = true,
        InnerOutline = new ColorF(1, 1, 1, 0.07f),
        ResizeOutside = 12,
        CornerAlong = 24,
        CornerFromTop = 24,
        FarCornersExclusive = true,
        ResizeInCorners = true,
        Margin = 25,
        // _header-bar.scss: headerbar min-height 47px, its box padded 6px 7px 7px; windowcontrols border-spacing 3px,
        // each button min-width 24px and padding 5px (34 x 34), its image a 24 px circle (16 px icon, padding 4px).
        // GNOME's own default layout, appmenu:close, unless the desktop says otherwise.
        TitleBarHeight = 47,
        ButtonSize = 34,
        ButtonGap = 3,
        ButtonSidePad = 6, // the header bar's 7 px padding, less its -1 px margin each side
        ButtonTopPad = 6,
        ButtonsEnd = [WindowPart.Close],
    };

    /// <summary>
    /// Windows 11's frame, drawn by DWM: the window has no margin of ours (DWM draws the shadow, the corners and the
    /// 1 px border outside the client area, which covers the whole window), no outline or corners of our own, and the
    /// title bar is 30 px with the caption buttons flush with the window's top and right edge, 46 x 30, minimise,
    /// maximise and close in that order (WindowsFrame has the native side).
    /// </summary>
    public static FrameStyle Windows { get; } = new()
    {
        Name = "windows",
        Active = [],
        Inactive = [],
        Margin = 0,
        TitleBarHeight = 30, // a system window's caption on Windows 11 at 100%, measured: its buttons span y 1 to 29 below the 1 px border
        ButtonSize = 30,
        ButtonWidth = 46,
        ButtonsEnd = [WindowPart.Minimize, WindowPart.Maximize, WindowPart.Close],
    };

    /// <summary>
    /// KWin's Breeze decoration (breeze 6.8, breezedecoration.cpp), from breezerc's [Common] and kdeglobals' [KDE] in
    /// <paramref name="configDirs"/>, most important first: ShadowSize picks two shadows from s_shadowParams, each a
    /// radius taken as twice the standard deviation (breezeboxshadowrenderer.cpp), cast by the window inset by 3 px
    /// (Shadow_Overlap) and moved by the size's offset and the shadow's own, with the window's radius plus 0.5;
    /// ShadowStrength / 255 scales their alpha, ShadowColor colours them, and an inactive window's is half as strong,
    /// changing over 100 ms x AnimationDurationFactor. The radius is 2.5 x smallSpacing (2 on Wayland), its bottom
    /// corners square without RoundedCorners. OutlineEnabled draws the outline. The edge is taken from 10 px outside
    /// (largeSpacing), a corner from 20 px along an edge (2 x largeSpacing) and from 24 down a side from the top
    /// (the title bar's 4 px top padding plus 20), as measured on KWin 6.8 with no window borders, Breeze's default.
    /// The surface reaches as far as Breeze's shadow texture does past the window on its widest side.
    /// </summary>
    public static FrameStyle Breeze(IReadOnlyList<string> configDirs)
    {
        var breeze = ReadIni(configDirs, "breezerc", "Common");
        var kde = ReadIni(configDirs, "kdeglobals", "KDE");
        var windeco = ReadIni(configDirs, "breezerc", "Windeco");
        var kwin = ReadIni(configDirs, "kwinrc", "org.kde.kdecoration2");
        var wm = ReadIni(configDirs, "kdeglobals", "WM");
        ColorF red = ParseColor(ReadIni(configDirs, "kdeglobals", "Colors:Header][Inactive").GetValueOrDefault("ForegroundNegative"))
            ?? ParseColor(ReadIni(configDirs, "kdeglobals", "Colors:Header").GetValueOrDefault("ForegroundNegative"))
            ?? new ColorF(218 / 255f, 68 / 255f, 83 / 255f);
        // KWin's defaults: the window menu and on-all-desktops left, help, minimise, maximise and close right.
        var (start, end) = ParseKWinButtons(kwin.GetValueOrDefault("ButtonsOnLeft", "MS"), kwin.GetValueOrDefault("ButtonsOnRight", "HIAX"));
        // The title font, kdeglobals' [WM] activeFont (Noto Sans 10 by default), in px at 96 dpi. KDecoration's gridUnit
        // is the height of its 'M' rounded up to even, the title bar the taller of the font and the button plus 4 px
        // above and below (TitleBar_TopMargin, TitleBar_BottomMargin x smallSpacing). Taken with Noto Sans's metrics
        // (cap height 0.714, ascent 1.069, descent 0.293 of the em): 10 pt gives 10, 20 px buttons and a 28 px bar,
        // as measured on KWin 6.8.
        float pt = ParseFloat(wm.GetValueOrDefault("activeFont")?.Split(',') is { Length: > 1 } f ? f[1] : null, 10);
        float px = pt * 96 / 72;
        int grid = (int)MathF.Ceiling(px * 0.714f - 0.01f);
        if (grid % 2 != 0) grid++;
        float button = windeco.GetValueOrDefault("ButtonSize") switch
        {
            "ButtonTiny" => grid,
            "ButtonSmall" => (int)(grid * 1.5f),
            "ButtonLarge" => (int)(grid * 2.5f),
            "ButtonVeryLarge" => (int)(grid * 3.5f),
            _ => grid * 2,
        };
        float fontHeight = MathF.Round(px * 1.069f) + MathF.Round(px * 0.293f);
        string size = breeze.GetValueOrDefault("ShadowSize", "ShadowLarge");
        // s_shadowParams: (offset y, shadow1 radius, opacity, shadow2 radius, opacity, offset y)
        (int Offset, int R1, float A1, int R2, float A2, int O2)? p = size switch
        {
            "ShadowNone" => null,
            "ShadowSmall" => (4, 16, 1f, 8, 0.4f, -2),
            "ShadowMedium" => (8, 32, 0.9f, 16, 0.3f, -4),
            "ShadowVeryLarge" => (16, 64, 0.7f, 32, 0.1f, -8),
            _ => (12, 48, 0.8f, 24, 0.2f, -6),
        };
        float strength = Math.Clamp(ParseInt(breeze.GetValueOrDefault("ShadowStrength"), 255), 0, 255) / 255f;
        ColorF color = ParseColor(breeze.GetValueOrDefault("ShadowColor")) ?? ColorF.Black;
        bool rounded = ParseBool(breeze.GetValueOrDefault("RoundedCorners"), true);
        bool outline = ParseBool(breeze.GetValueOrDefault("OutlineEnabled"), true);
        float contrast = ParseFloat(kde.GetValueOrDefault("frameContrast"), 0.2f);
        float factor = MathF.Max(0, ParseFloat(kde.GetValueOrDefault("AnimationDurationFactor"), 1f));
        const float Radius = 2.5f * 2, Overlap = 3, LargeSpacing = 10;
        FrameShadow[] active = [], inactive = [];
        int margin = (int)LargeSpacing;
        if (p is { } s)
        {
            active = [new(0, s.Offset, s.R1 * 0.5f, -Overlap, s.A1 * strength), new(0, s.Offset + s.O2, s.R2 * 0.5f, -Overlap, s.A2 * strength)];
            inactive = [active[0] with { Alpha = active[0].Alpha * 0.5f }, active[1] with { Alpha = active[1].Alpha * 0.5f }];
            // The texture: the box (twice the wider blur extent and 1) grown by each shadow's extent and offset,
            // the box centred in it; the window lies 3 px out from the box, moved back by the size's offset.
            int e1 = BlurExtent(s.R1), e2 = BlurExtent(s.R2);
            int box = 2 * Math.Max(e1, e2) + 1;
            int canvasW = Math.Max(box + 2 * e1, box + 2 * e2), canvasH = Math.Max(box + 2 * e1, box + 2 * e2 + Math.Abs(s.O2));
            float side = (canvasW - box) / 2f - Overlap, below = (canvasH - box) / 2f - Overlap + s.Offset;
            margin = Math.Max(margin, (int)MathF.Ceiling(MathF.Max(side, below))); // Large: 65 at the sides, 77 below
        }
        return new FrameStyle
        {
            Name = "breeze",
            TopCorner = Radius,
            BottomCorner = rounded ? Radius : 0,
            SnapCorner = true,
            ShadowCornerExtra = 0.5f,
            ShadowColor = color,
            Active = active,
            Inactive = inactive,
            FadeSeconds = 0.1 * factor,
            OutlineContrast = outline ? contrast : 0,
            ResizeOutside = LargeSpacing,
            CornerAlong = 2 * LargeSpacing,
            CornerFromTop = 4 + 2 * LargeSpacing,
            Margin = margin + 1, // and a pixel for the outline
            TitleBarHeight = MathF.Max(fontHeight, button) + 8,
            ButtonsStart = start,
            ButtonsEnd = end,
            ButtonSize = button,
            ButtonGap = 4, // TitleBar_ButtonSpacing x smallSpacing
            ButtonSidePad = 4, // TitleBar_SideMargin x smallSpacing
            ButtonTopPad = 4, // TitleBar_TopMargin x smallSpacing
            CloseColor = red,
            CloseAlwaysRed = ParseBool(breeze.GetValueOrDefault("OutlineCloseButton"), false),
        };
    }

    /// <summary>
    /// Which edge a press at (<paramref name="x"/>, <paramref name="y"/>) resizes the floating window from, in
    /// logical px from its top-left corner, the window <paramref name="w"/> x <paramref name="h"/>: from outside it
    /// as far as <see cref="ResizeOutside"/>, a corner as far along an edge as <see cref="CornerAlong"/> (down a side
    /// from the top, <see cref="CornerFromTop"/>), and with <see cref="ResizeInCorners"/> the curve cut from a rounded
    /// corner too.
    /// </summary>
    public FrameEdge EdgeAt(float x, float y, float w, float h)
    {
        float reach = ResizeOutside;
        if (x < -reach || y < -reach || x >= w + reach || y >= h + reach) return FrameEdge.None;
        // From the far edge a corner reaches CornerAlong px, Breeze counting the pixel at that distance and GTK not.
        float far = FarCornersExclusive ? 1 : 0;
        bool nearBottom = h - y + far <= CornerAlong, nearRight = w - x + far <= CornerAlong;
        if (x < 0) return y < CornerFromTop ? FrameEdge.TopLeft : nearBottom ? FrameEdge.BottomLeft : FrameEdge.Left;
        if (x >= w) return y < CornerFromTop ? FrameEdge.TopRight : nearBottom ? FrameEdge.BottomRight : FrameEdge.Right;
        if (y < 0) return x < CornerAlong ? FrameEdge.TopLeft : nearRight ? FrameEdge.TopRight : FrameEdge.Top;
        if (y >= h) return x < CornerAlong ? FrameEdge.BottomLeft : nearRight ? FrameEdge.BottomRight : FrameEdge.Bottom;
        if (!ResizeInCorners) return FrameEdge.None;
        if (OutsideCurve(x, y, TopCorner)) return FrameEdge.TopLeft;
        if (OutsideCurve(w - x, y, TopCorner)) return FrameEdge.TopRight;
        if (OutsideCurve(x, h - y, BottomCorner)) return FrameEdge.BottomLeft;
        if (OutsideCurve(w - x, h - y, BottomCorner)) return FrameEdge.BottomRight;
        return FrameEdge.None;
    }

    // (dx, dy) from a corner: in its r x r box and outside the circle of radius r centred r in from it.
    private static bool OutsideCurve(float dx, float dy, float r)
    {
        if (r <= 0 || dx >= r || dy >= r) return false;
        float cx = r - dx, cy = r - dy;
        return cx * cx + cy * cy > r * r;
    }

    // breezeboxshadowrenderer.cpp calculateBlurRadius(calculateBlurStdDev(radius)).
    private static int BlurExtent(int radius) => Math.Max(2, (int)Math.Floor(radius * 0.5 * (3 * Math.Sqrt(2 * Math.PI) / 4 * 1.5) + 0.5));

    /// <summary>
    /// The shadow's layers at <paramref name="active"/> (0 inactive to 1 active) into <paramref name="into"/>, each
    /// part a step between the two lists as a CSS transition of box-shadow moves.
    /// </summary>
    public int ShadowsAt(float active, Span<FrameShadow> into)
    {
        int n = Math.Min(Math.Min(Active.Length, Inactive.Length), into.Length);
        for (int i = 0; i < n; i++)
        {
            FrameShadow a = Inactive[i], b = Active[i];
            into[i] = new(a.X + (b.X - a.X) * active, a.Y + (b.Y - a.Y) * active, a.Sigma + (b.Sigma - a.Sigma) * active,
                a.Spread + (b.Spread - a.Spread) * active, a.Alpha + (b.Alpha - a.Alpha) * active);
        }
        return n;
    }

    /// <summary>
    /// How active the frame looks <paramref name="elapsed"/> seconds into a change towards <paramref name="toActive"/>
    /// that began at progress <paramref name="fromProgress"/> showing <paramref name="fromValue"/> (each 0 to 1).
    /// Returns the progress and the value shown.
    /// </summary>
    public (float Progress, float Value) Fade(float fromProgress, float fromValue, bool toActive, double elapsed)
    {
        float target = toActive ? 1 : 0;
        if (FadeSeconds <= 0) return (target, target);
        if (CssEaseOut)
        {
            // A CSS transition starts from what is shown, its duration cut by how much of the way is left (CSS
            // Transitions, reversing shortening), its curve run whole.
            float left = MathF.Abs(target - fromValue);
            if (left <= 0) return (target, target);
            float u = (float)Math.Clamp(elapsed / (FadeSeconds * left), 0, 1);
            float v = fromValue + (target - fromValue) * CubicBezier(0, 0, 0.58f, 1, u);
            return (v, v);
        }
        // QVariantAnimation keeps one progress, run backwards to deactivate, and Breeze swaps the curve with it.
        float step = (float)(elapsed / FadeSeconds);
        float p = Math.Clamp(toActive ? fromProgress + step : fromProgress - step, 0, 1);
        return (p, toActive ? 1 - (1 - p) * (1 - p) * (1 - p) : p * p * p);
    }

    // y of a CSS cubic-bezier(x1, y1, x2, y2) at x, by bisection.
    private static float CubicBezier(float x1, float y1, float x2, float y2, float x)
    {
        if (x <= 0) return 0;
        if (x >= 1) return 1;
        float lo = 0, hi = 1, t = x;
        for (int i = 0; i < 24; i++)
        {
            t = (lo + hi) * 0.5f;
            if (Bezier(x1, x2, t) < x) lo = t; else hi = t;
        }
        return Bezier(y1, y2, t);
    }

    private static float Bezier(float a, float b, float t)
    {
        float u = 1 - t;
        return 3 * u * u * t * a + 3 * u * t * t * b + t * t * t;
    }

    // KConfig's cascade: $XDG_CONFIG_HOME (or ~/.config), then each of $XDG_CONFIG_DIRS (or /etc/xdg).
    private static List<string> KdeConfigDirs()
    {
        var dirs = new List<string>();
        string? home = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrEmpty(home))
        {
            string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(user)) home = Path.Combine(user, ".config");
        }
        if (!string.IsNullOrEmpty(home)) dirs.Add(home);
        string? more = Environment.GetEnvironmentVariable("XDG_CONFIG_DIRS");
        dirs.AddRange(string.IsNullOrEmpty(more) ? ["/etc/xdg"] : more.Split(':', StringSplitOptions.RemoveEmptyEntries));
        return dirs;
    }

    // One group of a KDE config file, the first file in the cascade to set a key winning.
    internal static Dictionary<string, string> ReadIni(IReadOnlyList<string> dirs, string file, string group)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string dir in dirs)
        {
            string path = Path.Combine(dir, file);
            string[] lines;
            try { if (!File.Exists(path)) continue; lines = File.ReadAllLines(path); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            bool inGroup = false;
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                if (line[0] == '[') { inGroup = line == "[" + group + "]"; continue; }
                if (!inGroup) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line[..eq].Trim();
                int locale = key.IndexOf('[');
                if (locale >= 0) continue; // a localised or flagged key ([$e], [de]): not one of ours
                values.TryAdd(key, line[(eq + 1)..].Trim());
            }
        }
        return values;
    }

    /// <summary>QColor::lighter (factor 150) and darker (200): the HSV value scaled, saturation giving way past white.</summary>
    public static ColorF QtLighter(ColorF c, float factor)
    {
        float max = MathF.Max(c.R, MathF.Max(c.G, c.B)), min = MathF.Min(c.R, MathF.Min(c.G, c.B));
        float h = 0, sat = max > 0 ? (max - min) / max : 0, v = max;
        if (max > min)
        {
            float d = max - min;
            h = max == c.R ? (c.G - c.B) / d : max == c.G ? 2 + (c.B - c.R) / d : 4 + (c.R - c.G) / d;
            if (h < 0) h += 6;
        }
        v *= factor;
        if (v > 1) { sat = MathF.Max(0, sat - (v - 1)); v = 1; }
        int i = (int)MathF.Floor(h) % 6;
        float fr = h - MathF.Floor(h), p = v * (1 - sat), q = v * (1 - sat * fr), t = v * (1 - sat * (1 - fr));
        return i switch
        {
            0 => new(v, t, p, c.A), 1 => new(q, v, p, c.A), 2 => new(p, v, t, c.A),
            3 => new(p, q, v, c.A), 4 => new(t, p, v, c.A), _ => new(v, p, q, c.A),
        };
    }

    private static int ParseInt(string? s, int fallback) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : fallback;
    private static float ParseFloat(string? s, float fallback) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : fallback;
    private static bool ParseBool(string? s, bool fallback) => s == null ? fallback : s.Equals("true", StringComparison.OrdinalIgnoreCase) || s is "1" or "on" or "yes";

    // KConfig's colour: "r,g,b" or "r,g,b,a", 0 to 255, or #rrggbb.
    private static ColorF? ParseColor(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        if (s[0] == '#') return ColorF.TryParseHex(s, out ColorF c) ? c : null;
        string[] parts = s.Split(',');
        if (parts.Length is < 3 or > 4) return null;
        Span<float> v = stackalloc float[4] { 255, 255, 255, 255 };
        for (int i = 0; i < parts.Length; i++)
            if (!float.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v[i])) return null;
        return new ColorF(v[0] / 255, v[1] / 255, v[2] / 255, v[3] / 255);
    }
}
