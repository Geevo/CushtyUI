// The gallery's look: its own light and dark themes, the accents a user can pick, the type scale and the icons.
// Every page draws from these, so the whole app changes together.

using GpuCs;
using GpuCs.Imaging;
using GpuCs.UI;

public static class Look
{
    // Type scale (logical px).
    public const float Caption = 12;
    public const float Small = 13;
    public const float Body = 14;
    public const float Lead = 16;
    public const float Heading = 18;
    public const float Title = 32;
    public const float Display = 52;

    // Corner radii: controls, cards, big panels.
    public const float ControlRadius = 10;
    public const float CardRadius = 16;
    public const float PanelRadius = 22;

    public static readonly string[] AccentNames = ["Violet", "Blue", "Teal", "Green", "Amber", "Rose"];

    public static readonly ColorF[] Accents =
    [
        ColorF.FromRgb(0x7357FF),
        ColorF.FromRgb(0x2F7BFF),
        ColorF.FromRgb(0x0FA89A),
        ColorF.FromRgb(0x22A55B),
        ColorF.FromRgb(0xF29A0B),
        ColorF.FromRgb(0xF0446A),
    ];

    // A second colour for each accent, for gradients: the accent turned along the hue wheel.
    private static readonly ColorF[] Partners =
    [
        ColorF.FromRgb(0x18B6F5),
        ColorF.FromRgb(0x8B5CF6),
        ColorF.FromRgb(0x3B82F6),
        ColorF.FromRgb(0x0EA5E9),
        ColorF.FromRgb(0xF0446A),
        ColorF.FromRgb(0xF59E0B),
    ];

    public static ColorF Partner(int accent) => Partners[accent];

    private static readonly Theme DarkBase = Theme.Dark with
    {
        // The gallery's type scale (Look's), which .Caption() to .Display() set text to.
        CaptionSize = Caption,
        SmallSize = Small,
        FontSize = Body,
        LeadSize = Lead,
        HeadingSize = Heading,
        TitleSize = Title,
        DisplaySize = Display,
        // A thin bar that widens and comes up under the pointer, so it's easy to grab.
        ScrollbarHoverThickness = 10,
        ScrollbarHover = new ColorF(1, 1, 1, 0.5f),
        Background = ColorF.FromRgb(0x0B0C10),
        Surface = ColorF.FromRgb(0x14161C),
        RaisedSurface = ColorF.FromRgb(0x1C1F27),
        Border = new ColorF(1, 1, 1, 0.08f),
        Text = ColorF.FromRgb(0xECEDF1),
        MutedText = ColorF.FromRgb(0x8C91A2),
        Field = ColorF.FromRgb(0x101217),
        FieldBorder = new ColorF(1, 1, 1, 0.13f),
        Track = ColorF.FromRgb(0x2A2E39),
        Knob = ColorF.FromRgb(0xFFFFFF),
        KnobShadow = new ColorF(0, 0, 0, 0.35f),
        Hover = new ColorF(1, 1, 1, 0.05f),
        Pressed = new ColorF(1, 1, 1, 0.09f),
        Stripe = new ColorF(1, 1, 1, 0.03f),
        Error = ColorF.FromRgb(0xFF5C7A),
        SpellError = ColorF.FromRgb(0xFF5C7A),
        Success = ColorF.FromRgb(0x34D399),
        Warning = ColorF.FromRgb(0xFBBF24),
        Tooltip = ColorF.FromRgb(0x23262F),
        TooltipText = ColorF.FromRgb(0xECEDF1),
        Scrim = new ColorF(0, 0, 0, 0.6f),
        Radius = ControlRadius,
        Spring = new GpuCs.Motion.SpringSpec(0.26, 0.12),
        Glass = Theme.Dark.Glass with
        {
            Tint = new ColorF(0.09f, 0.10f, 0.13f, 0.55f),
            Blur = 16,
            Rim = new ColorF(1, 1, 1, 0.22f),
            Shadow = new BoxShadow(0, 12, 40, new ColorF(0, 0, 0, 0.45f)),
        },
    };

    private static readonly Theme LightBase = Theme.Light with
    {
        // The gallery's type scale (Look's), which .Caption() to .Display() set text to.
        CaptionSize = Caption,
        SmallSize = Small,
        FontSize = Body,
        LeadSize = Lead,
        HeadingSize = Heading,
        TitleSize = Title,
        DisplaySize = Display,
        // A thin bar that widens and comes up under the pointer, so it's easy to grab.
        ScrollbarHoverThickness = 10,
        ScrollbarHover = new ColorF(0, 0, 0, 0.5f),
        Background = ColorF.FromRgb(0xF3F3F6),
        Surface = ColorF.FromRgb(0xFFFFFF),
        RaisedSurface = ColorF.FromRgb(0xFFFFFF),
        Border = new ColorF(0.06f, 0.07f, 0.12f, 0.09f),
        Text = ColorF.FromRgb(0x15161B),
        MutedText = ColorF.FromRgb(0x565B6C),
        Field = ColorF.FromRgb(0xFFFFFF),
        FieldBorder = new ColorF(0.06f, 0.07f, 0.12f, 0.16f),
        Track = ColorF.FromRgb(0xE2E3EA),
        Knob = ColorF.FromRgb(0xFFFFFF),
        KnobShadow = new ColorF(0, 0, 0, 0.25f),
        Hover = new ColorF(0, 0, 0, 0.04f),
        Pressed = new ColorF(0, 0, 0, 0.08f),
        Stripe = new ColorF(0, 0, 0, 0.025f),
        // Deep enough to read as text on white and on the page, 4.5:1 or more.
        Error = ColorF.FromRgb(0xBE123C),
        SpellError = ColorF.FromRgb(0xE11D48),
        Success = ColorF.FromRgb(0x047857),
        Warning = ColorF.FromRgb(0xB45309),
        Tooltip = ColorF.FromRgb(0x1B1D24),
        TooltipText = ColorF.FromRgb(0xFFFFFF),
        Scrim = new ColorF(0.05f, 0.06f, 0.10f, 0.35f),
        Radius = ControlRadius,
        Spring = new GpuCs.Motion.SpringSpec(0.26, 0.12),
        Glass = Theme.Light.Glass with
        {
            Tint = new ColorF(1, 1, 1, 0.55f),
            Blur = 16,
            Rim = new ColorF(1, 1, 1, 0.9f),
            Shadow = new BoxShadow(0, 10, 32, new ColorF(0.1f, 0.1f, 0.2f, 0.12f)),
        },
    };

    /// <summary>The window's theme for a mode (0 light, 1 dark, 2 system) and an accent.</summary>
    public static Theme Make(int mode, int accent)
    {
        const int Amber = 4;
        ColorF color = Accents[accent];
        // Light text on every accent but amber, which is too light for it.
        ColorF onAccent = accent == Amber ? ColorF.FromRgb(0x1A1205) : ColorF.FromRgb(0xFFFFFF);
        Theme light = LightBase.WithAccent(color) with { OnAccent = onAccent, Selection = color.WithAlpha(0.22f) };
        Theme dark = DarkBase.WithAccent(color) with { OnAccent = onAccent, Selection = color.WithAlpha(0.38f) };
        return mode switch
        {
            0 => light,
            1 => dark,
            _ => Theme.Follow(light, dark),
        };
    }

    // An icon drawn as a line 1.75 px wide with round ends, from SVG path data on a 24 px grid.
    private static VectorPath Stroke(string path) =>
        VectorPath.Parse(path).WithStroke(1.75f, LineCap.Round, LineJoin.Round);

    public static readonly VectorPath Home = Stroke("M3 11l9-7 9 7v9a1 1 0 0 1-1 1h-5v-6h-6v6H4a1 1 0 0 1-1-1z");
    public static readonly VectorPath TextIcon = Stroke("M5 7V5h14v2M12 5v14M9 19h6");
    public static readonly VectorPath Toggle =
        Stroke("M8 6h8a6 6 0 0 1 0 12H8A6 6 0 0 1 8 6zM16 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6z");
    public static readonly VectorPath Field =
        Stroke("M4 7h16a1 1 0 0 1 1 1v8a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1V8a1 1 0 0 1 1-1zM7 10v4");
    public static readonly VectorPath Server = Stroke("M4 4h16v6H4zM4 14h16v6H4zM8 7h.01M8 17h.01M12 7h4M12 17h4");
    public static readonly VectorPath Monitor = Stroke("M3 4h18v12H3zM8 20h8M12 16v4");
    public static readonly VectorPath Laptop = Stroke("M5 5h14v10H5zM2 19h20");
    public static readonly VectorPath Chart = Stroke("M3 17l6-6 4 4 8-8M15 7h6v6");
    public static readonly VectorPath Pen = Stroke("M4 20h4L19 9l-4-4L4 16zM13.5 6.5l4 4");
    public static readonly VectorPath List = Stroke("M9 6h12M9 12h12M9 18h12M4 6h.01M4 12h.01M4 18h.01");
    public static readonly VectorPath Layout = Stroke("M4 4h16v16H4zM4 9h16M10 9v11");
    public static readonly VectorPath Menu = Stroke("M4 6h16M4 12h16M4 18h10");
    public static readonly VectorPath Dialog = Stroke("M5 4h14a1 1 0 0 1 1 1v10a1 1 0 0 1-1 1H9l-5 4V5a1 1 0 0 1 1-1z");
    public static readonly VectorPath Shapes =
        Stroke("M3 14h7v7H3zM17.5 3a3.5 3.5 0 1 1 0 7 3.5 3.5 0 0 1 0-7zM14 21l3.5-7 3.5 7z");
    public static readonly VectorPath Wave = Stroke("M2 12c2.5-6 5-6 7.5 0s5 6 7.5 0c1-2.5 2.5-3.5 5-3.5");
    public static readonly VectorPath Move =
        Stroke("M12 3v18M3 12h18M9 6l3-3 3 3M9 18l3 3 3-3M6 9l-3 3 3 3M18 9l3 3-3 3");
    public static readonly VectorPath Knob = Stroke("M12 3a9 9 0 1 1 0 18 9 9 0 0 1 0-18zM12 12l4-4");
    public static readonly VectorPath Board = Stroke("M4 4h4v16H4zM10 4h4v10h-4zM16 4h4v7h-4z");
    public static readonly VectorPath Inbox = Stroke("M3 13l3-8h12l3 8v6H3zM3 13h5l1.5 3h5L16 13h5");
    public static readonly VectorPath Folder =
        Stroke("M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z");
    public static readonly VectorPath Doc = Stroke("M6 3h8l4 4v14H6zM14 3v4h4M9 13h6M9 17h6");
    public static readonly VectorPath Mail =
        Stroke("M4 6h16a1 1 0 0 1 1 1v10a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1zM3.5 7l8.5 6 8.5-6");
    public static readonly VectorPath Sliders = Stroke("M4 7h10M18 7h2M4 17h4M12 17h8M16 5v4M10 15v4");
    public static readonly VectorPath Drop = Stroke("M12 3s6 7 6 11a6 6 0 0 1-12 0c0-4 6-11 6-11z");
    public static readonly VectorPath Spring =
        Stroke("M3 12c0-3 2.5-3 2.5 0s2.5 3 2.5 0 2.5-3 2.5 0 2.5 3 2.5 0 2.5-3 2.5 0 2.5 3 2.5 0 2-3 3-3");
    public static readonly VectorPath Globe =
        Stroke("M12 3a9 9 0 1 1 0 18 9 9 0 0 1 0-18zM3 12h18M12 3c3 3 3 15 0 18M12 3c-3 3-3 15 0 18");
    public static readonly VectorPath Search = Stroke("M11 4a7 7 0 1 1 0 14 7 7 0 0 1 0-14zM20 20l-4-4");
    public static readonly VectorPath Arrow = Stroke("M5 12h14M13 6l6 6-6 6").Directional();
    public static readonly VectorPath Plus = Stroke("M12 5v14M5 12h14");
    public static readonly VectorPath Heart =
        Stroke("M12 20s-7-4.5-7-10a4 4 0 0 1 7-2.6A4 4 0 0 1 19 10c0 5.5-7 10-7 10z");
    public static readonly VectorPath Bubble = Stroke("M4 5h16v11H9l-5 4z");
    public static readonly VectorPath Bolt = Stroke("M13 3L5 14h6l-1 7 8-11h-6z");
    public static readonly VectorPath Eye =
        Stroke("M2 12s3.5-7 10-7 10 7 10 7-3.5 7-10 7S2 12 2 12zM12 9a3 3 0 1 1 0 6 3 3 0 0 1 0-6z");
    public static readonly VectorPath Chip =
        Stroke("M7 7h10v10H7zM10 3v4M14 3v4M10 17v4M14 17v4M3 10h4M3 14h4M17 10h4M17 14h4");
    public static readonly VectorPath Sparkle =
        VectorPath.Parse("M12 2.5l2.2 6.3 6.3 2.2-6.3 2.2L12 19.5l-2.2-6.3L3.5 11l6.3-2.2z");
    public static readonly VectorPath Undo = Stroke("M9 14L4 9l5-5M4 9h11a5 5 0 0 1 0 10h-3");
    public static readonly VectorPath Revert = Stroke("M3 12a9 9 0 1 0 3-6.7L3 8M3 3v5h5");
    public static readonly VectorPath Bold = Stroke("M7 5h6a3.5 3.5 0 0 1 0 7H7zM7 12h7a3.5 3.5 0 0 1 0 7H7z");
    public static readonly VectorPath Italic = Stroke("M10 5h8M6 19h8M14 5l-4 14");
    public static readonly VectorPath TextSize = Stroke("M4 7V5h10v2M9 5v14M7 19h4M14 12h6M17 12v7M15.5 19h3");
    public static readonly VectorPath Align = Stroke("M4 6h16M4 10h10M4 14h16M4 18h10");
    public static readonly VectorPath Hash = Stroke("M5 9h14M5 15h14M10 4L8 20M16 4l-2 16");
    public static readonly VectorPath Open =
        Stroke("M14 4h6v6M20 4l-9 9M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5");
    public static readonly VectorPath Star =
        Stroke("M12 3l2.8 5.7 6.2.9-4.5 4.4 1.1 6.2L12 17.3 6.4 20.2l1.1-6.2L3 9.6l6.2-.9z");
    public static readonly VectorPath Palette =
        Stroke("M12 3a9 9 0 1 0 0 18c1.5 0 2-1 2-2s-1-1.5-1-2.5 1-1.5 2-1.5h2a4 4 0 0 0 4-4c0-4.4-4-8-9-8z" +
            "M7.5 11.5h.01M10 7.5h.01M15 7.5h.01");
    public static readonly VectorPath Copy = Stroke("M8 8h12v12H8zM16 8V4H4v12h4");
    public static readonly VectorPath Trash = Stroke("M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3");
    public static readonly VectorPath Check = Stroke("M5 12.5l4.5 4.5L19 7.5");
    public static readonly VectorPath Underline = Stroke("M7 4v7a5 5 0 0 0 10 0V4M5 20h14");
    public static readonly VectorPath Strike =
        Stroke("M4 12h16M16.5 7C15.7 5.4 14 4.5 12 4.5c-2.5 0-4.2 1.3-4.2 3.2 0 1.2.6 2 1.7 2.6" +
            "M7.5 16.5c.8 1.8 2.6 3 4.7 3 2.5 0 4.3-1.3 4.3-3.3 0-.8-.2-1.4-.7-1.9");
    public static readonly VectorPath CodeMark = Stroke("M8 7l-5 5 5 5M16 7l5 5-5 5");
    public static readonly VectorPath Numbered =
        Stroke("M10 6h11M10 12h11M10 18h11M4 4h1.5v5M3.5 9h3.5" +
            "M3.5 14.5c.3-.9 1-1.3 1.8-1.3 1 0 1.7.6 1.7 1.4 0 1.4-3.5 2.3-3.5 4.4h3.5");
    public static readonly VectorPath Quote = Stroke("M5 5v14M10 7h10M10 12h10M10 17h6");
    public static readonly VectorPath CodeBlock = Stroke("M4 4h16v16H4zM10 9l-3 3 3 3M14 9l3 3-3 3");
    public static readonly VectorPath Indent = Stroke("M4 5h16M11 10h9M11 14h9M4 19h16M4 9l3 3-3 3");
    public static readonly VectorPath Outdent = Stroke("M4 5h16M11 10h9M11 14h9M4 19h16M7 9l-3 3 3 3");
    public static readonly VectorPath Link =
        Stroke("M10 14a4 4 0 0 0 5.7 0l3.2-3.2a4 4 0 0 0-5.7-5.7l-1 1" +
            "M14 10a4 4 0 0 0-5.7 0l-3.2 3.2a4 4 0 0 0 5.7 5.7l1-1");
    public static readonly VectorPath Redo = Stroke("M15 14l5-5-5-5M20 9H9a5 5 0 0 0 0 10h3");
    public static readonly VectorPath StarFill =
        VectorPath.Parse("M12 2.5l2.94 5.96 6.56.95-4.75 4.63 1.12 6.54L12 17.5l-5.87 3.08 1.12-6.54" +
            "L2.5 9.41l6.56-.95z");
    public static readonly VectorPath Archive = Stroke("M3 4h18v4H3zM5 8v11a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1V8M10 12h4");
    public static readonly VectorPath Back = Stroke("M19 12H5M11 6l-6 6 6 6");
    public static readonly VectorPath Forward = Stroke("M5 12h14M13 6l6 6-6 6");
    public static readonly VectorPath Up = Stroke("M12 19V5M6 11l6-6 6 6");
    public static readonly VectorPath FolderPlus =
        Stroke("M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2zM12 10v6M9 13h6");
    public static readonly VectorPath Chevron = Stroke("M9 6l6 6-6 6");
    public static readonly VectorPath FileIcon = Stroke("M6 3h8l4 4v14H6zM14 3v4h4");
    public static readonly VectorPath Clock = Stroke("M12 3.5a8.5 8.5 0 1 1 0 17 8.5 8.5 0 0 1 0-17zM12 7.5V12l3 2");
    public static readonly VectorPath Steps =
        Stroke("M4 6.5l1.5 1.5 3-3M4 13.5l1.5 1.5 3-3M11 7h9M11 14h9M11 19.5h9M4.5 19.5h3");
    public static readonly VectorPath Bell = Stroke("M6 16V11a6 6 0 0 1 12 0v5l1.5 2h-15zM10 20a2 2 0 0 0 4 0");
    public static readonly VectorPath Eraser = Stroke("M4 7V5h12v2M10 5L7.5 19M14 14l6 6M20 14l-6 6");
}
