// Layout: rows and columns with their gaps and alignment, growth, wrapping, the grid, splitters, scrolling,
// absolute placement, tabs, expanders and accordions. Every stage is live: change a setting and the boxes spring to
// their places.

using GpuCs;
using GpuCs.UI;

public sealed partial class GalleryApp
{
    private static readonly string[] Directions = ["Row", "Column"];
    private static readonly string[] Justifies = ["Start", "Center", "End", "Between", "Around"];
    private static readonly string[] Aligns = ["Stretch", "Start", "Center", "End"];
    private static readonly string[] JustifyNames = ["Start", "Center", "End", "SpaceBetween", "SpaceAround"];
    private static readonly string[] AlignNames = ["Stretch", "Start", "Center", "End"];
    private static readonly string[] Tags =
    [
        "Typography", "Spacing", "Colour", "Motion", "Glass", "Shadows", "Icons", "Grids", "Splitters", "Scrolling",
        "Tabs", "Focus", "Accessibility", "Dark mode", "Springs",
    ];
    private const string Digits = "123456789";
    private static readonly string[] GrowLabels = ["Grow(1)", "Grow(2)", "Grow(3)"];
    private static readonly string[] GridPresets = ["Feature", "Columns", "Even"];
    private static readonly string[] GridTileNames =
        ["Revenue", "Visitors", "Orders", "Refunds", "Uptime", "Signups"];

    // Each preset puts the six tiles in a 4 by 3 grid: column, row, column span, row span. Even gives only the
    // spans and lets the grid place the tiles in the next free cells, in order.
    private static readonly (int Column, int Row, int ColumnSpan, int RowSpan)[][] GridCells =
    [
        [(0, 0, 2, 2), (2, 0, 2, 1), (2, 1, 1, 1), (3, 1, 1, 1), (0, 2, 1, 1), (1, 2, 3, 1)],
        [(0, 0, 1, 3), (1, 0, 2, 1), (3, 0, 1, 2), (1, 1, 1, 2), (2, 1, 1, 2), (3, 2, 1, 1)],
        [(-1, -1, 2, 1), (-1, -1, 2, 1), (-1, -1, 2, 1), (-1, -1, 2, 1), (-1, -1, 2, 1), (-1, -1, 2, 1)],
    ];

    private static readonly string[] SectionTabs = ["Overview", "Activity", "Members", "Settings"];
    private static readonly string[] TabTexts =
    [
        "A tab list is one Tab stop. Left and Right move between tabs and select them, and Ctrl+Tab cycles from "
            + "anywhere in the window.",
        "The underline slides to the selected tab on the theme's spring. When the tabs don't fit, the row scrolls "
            + "sideways and keeps the selected one in view.",
        "Put the selected tab's content in a TabPanel under the tabs. "
            + "Screen readers read it as the panel of that tab.",
        "Only the selected tab's panel is described, so a hidden tab costs nothing.",
    ];
    private static readonly string[] Questions =
    [
        "What is an accordion for?",
        "Can more than one section be open?",
        "Do the sections below move?",
    ];
    private static readonly string[] Answers =
    [
        "A long page of answers or settings, where only a few are wanted at a time. "
            + "Each section is an expander with a rule between them.",
        "Which sections are open is the app's. This one keeps one open: opening a section closes the last, "
            + "and opening it again closes it.",
        "Yes. The accordion animates, so as a section opens the ones below slide down to make room, "
            + "and slide back as it shuts.",
    ];

    private int _flexDirection;
    private int _justify;
    private int _align = 2;
    private readonly SliderState _flexGap = new(0, 40, 12, step: 1);
    private readonly SliderState _wrapWidth = new(220, 920, 560, step: 1);
    private readonly int[] _grow = [1, 2, 1];
    private int _gridPreset;
    private readonly SplitState _splitSide = new(220, 140, 260);
    private readonly SplitState _splitStack = new(150, 70, 70);
    private readonly SliderState _placeX = new(0, 100, 15, step: 1);
    private readonly SliderState _placeY = new(0, 100, 25, step: 1);
    private float _stageWidth = 400;
    private float _wrapRoom = 900;
    private int _sectionTab;

    private float WrapShown => MathF.Min(_wrapWidth.Value, _wrapRoom);
    // The sliders go from 0 to 100 percent of the room the 56 px box has to move in the stage, 220 px tall.
    private float PlaceX => MathF.Round(_placeX.Value / 100 * MathF.Max(0, _stageWidth - 56));
    private float PlaceY => MathF.Round(_placeY.Value / 100 * (220 - 56));
    private bool _advanced;
    private bool _proxy = true;
    private bool _offline;
    private int _openQuestion = 0;

    private void LayoutPage(Ui<Command> ui)
    {
        Header(ui, "COMPONENTS", "Layout",
            "Rows and columns that space, align, grow and wrap their children, the grid, splitters, scrolling, "
            + "absolute placement, tabs and expanders. Change a setting and the boxes spring to their new places.");
        FlexCard(ui, 2);
        using (ui.Grid(key: 3, gap: 16, columns: 2))
        {
            GrowCard(ui, 1);
            GridCard(ui, 2);
        }
        WrapCard(ui, 4);
        SplitCard(ui, 5);
        using (ui.Grid(key: 6, gap: 16, columns: 2))
        {
            ScrollCard(ui, 1);
            PlaceCard(ui, 2);
        }
        using (ui.Grid(key: 7, gap: 16, columns: 2))
        {
            TabsCard(ui, 1);
            DisclosureCard(ui, 2);
        }
    }

    // Rows and columns: direction, justify, align and gap, with the builder that makes what is shown.
    private void FlexCard(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        using (Card(ui, key, "Rows and columns",
            "A row or a column lays its children out along one axis. Justify spreads them along it, "
            + "align places them across it, and the gap spaces them."))
        {
            using (ui.Row(key: 1, gap: 16, wrapItems: true, alignItems: Align.Center))
            {
                using (ui.Segmented(key: 1, label: "Direction"))
                {
                    for (int i = 0; i < Directions.Length; i++)
                        ui.Segment(_flexDirection == i, new Msg(Act.FlexDirection, i), Directions[i], key: i + 1);
                }
                using (ui.Segmented(key: 2, label: "Justify"))
                {
                    for (int i = 0; i < Justifies.Length; i++)
                        ui.Segment(_justify == i, new Msg(Act.FlexJustify, i), Justifies[i], key: i + 1);
                }
                using (ui.Segmented(key: 3, label: "Align"))
                {
                    for (int i = 0; i < Aligns.Length; i++)
                        ui.Segment(_align == i, new Msg(Act.FlexAlign, i), Aligns[i], key: i + 1);
                }
                using (ui.Row(key: 4, gap: 10, alignItems: Align.Center))
                {
                    ui.Text("Gap", key: 1, fontSize: Look.Small, textColor: theme.MutedText);
                    ui.Slider(_flexGap, new Msg(Act.FlexGap), key: 2, label: "Gap", width: 140);
                    Span<char> buffer = stackalloc char[16];
                    ui.Text(
                        Format(buffer, $"{_flexGap.Value:0} px"),
                        key: 3,
                        width: 40,
                        fontSize: Look.Small,
                        textColor: theme.MutedText);
                }
            }

            bool row = _flexDirection == 0;
            bool stretch = _align == 0;
            ColorF partner = Look.Partner(_accent);
            using (ui.Column(
                key: 2,
                role: Role.Group,
                label: "Stage",
                fillWidth: true,
                height: row ? 260 : 300,
                padding: 16,
                gap: _flexGap.Value,
                alignItems: (Align)_align,
                justify: (Justify)_justify,
                radius: Look.ControlRadius,
                fill: StageFill(theme),
                border: (1, theme.Border),
                clip: true).Direction(row ? Axis.Row : Axis.Column))
            {
                ReadOnlySpan<(float W, float H)> sizes = [(64, 48), (110, 80), (56, 104), (88, 60)];
                for (int i = 0; i < sizes.Length; i++)
                {
                    // Each box a step further from the accent towards its partner.
                    ColorF from = theme.Accent.Mix(partner, 0.2f * i).ReadableOn(theme.OnAccent);
                    ColorF to = partner.Mix(theme.Accent, 0.2f * i).ReadableOn(theme.OnAccent);
                    using (Element<Command> box = ui.Column(
                        key: i + 1,
                        role: Role.Decoration,
                        center: true,
                        radius: 10).LinearGradient(from, to, 135))
                    {
                        // In a column the boxes are half as tall, so all four and the widest gap fit the stage.
                        // Stretched, a box keeps only its length along the axis and fills the stage across it.
                        float height = row ? sizes[i].H : sizes[i].H * 0.5f;
                        if (!stretch)
                            box.Size(sizes[i].W, height);
                        else if (row)
                            box.Width(sizes[i].W);
                        else
                            box.Height(height);
                        ui.Text(Digits.AsSpan(i, 1), key: 1, bold: true, textColor: theme.OnAccent);
                    }
                }
            }

            Span<char> code = stackalloc char[128];
            ReadOnlySpan<char> call = Format(code,
                $"ui.{Directions[_flexDirection]}().Justify(Justify.{JustifyNames[_justify]})"
                + $".AlignItems(Align.{AlignNames[_align]}).Gap({_flexGap.Value:0})");
            Code(ui, 3, call);
        }
    }

    // Growth: children share the space left over by their weights. Click one to change its weight.
    private void GrowCard(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        using (Card(ui, key, "Growth",
            "Children with Grow share what is left of the row by their weights. Click a box to change its weight. "
            + "The last box has a fixed width."))
        {
            using (ui.Row(key: 1, fillWidth: true, height: 88, gap: 8))
            {
                for (int i = 0; i < _grow.Length; i++)
                {
                    string text = GrowLabels[_grow[i] - 1];
                    // The heavier the weight, the stronger the tint.
                    int weight = _grow[i];
                    float alpha = theme.IsDark ? 0.14f + (0.08f * weight) : 0.08f + (0.06f * weight);
                    float hoverAlpha = theme.IsDark ? 0.20f + (0.08f * weight) : 0.12f + (0.06f * weight);
                    using (ui.Column(
                        key: i + 1,
                        role: Role.Button,
                        label: text,
                        fillHeight: true,
                        center: true,
                        gap: 2,
                        radius: 10,
                        fill: theme.Accent.WithAlpha(alpha),
                        hoverFill: theme.Accent.WithAlpha(hoverAlpha),
                        pressedFill: theme.Accent.WithAlpha(0.40f),
                        onClick: new Msg(Act.GrowWeight, i)).Grow(weight))
                    {
                        ui.Text(
                            text,
                            key: 1,
                            role: Role.Decoration,
                            fontSize: Look.Small,
                            bold: true,
                            textColor: theme.Text);
                    }
                }
                using (ui.Column(
                    key: 9,
                    role: Role.Decoration,
                    width: 72,
                    fillHeight: true,
                    center: true,
                    radius: 10,
                    border: (1, theme.FieldBorder)))
                    ui.Text("72 px", key: 1, fontSize: Look.Small, textColor: theme.MutedText);
            }
            using (ui.Row(key: 2, gap: 8, alignItems: Align.Center))
            {
                bool even = _grow[0] == 1 && _grow[1] == 1 && _grow[2] == 1;
                ui.Button(new Msg(Act.GrowReset), "Even them out", key: 1, disabled: even);
                ui.Text(
                    "Weights go 1, 2, 3, then back to 1.",
                    key: 2,
                    wrap: true,
                    fontSize: Look.Small,
                    textColor: theme.MutedText);
            }
        }
    }

    // The grid: tracks, and cells that span them. A preset moves the tiles between cells.
    private void GridCard(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        using (Card(ui, key, "Grid",
            "Column and row tracks, and children that span cells. "
            + "Pick a layout and the tiles move to their new cells."))
        {
            using (ui.Segmented(key: 1, label: "Grid layout", alignSelf: Align.Start))
            {
                for (int i = 0; i < GridPresets.Length; i++)
                    ui.Segment(_gridPreset == i, new Msg(Act.GridPreset, i), GridPresets[i], key: i + 1);
            }
            (int Column, int Row, int ColumnSpan, int RowSpan)[] cells = GridCells[_gridPreset];
            ColorF firstFill = theme.Accent.WithAlpha(theme.IsDark ? 0.30f : 0.16f);
            using (ui.Grid(
                key: 2,
                role: Role.Group,
                label: "Tiles",
                gap: 8,
                columns: 4).Rows(Track.Px(64), Track.Px(64), Track.Px(64)))
            {
                for (int i = 0; i < cells.Length; i++)
                {
                    (int column, int row, int columnSpan, int rowSpan) = cells[i];
                    // A tile of three cells or more has room for its value in the heading size.
                    bool big = columnSpan * rowSpan >= 3;
                    ColorF fill = i == 0 ? firstFill : StageFill(theme);
                    float sides = ui.ByWidth(Wide, 6, 10);
                    using (Element<Command> tile = ui.Column(
                        key: i + 1,
                        role: Role.Decoration,
                        padding: (sides, 8),
                        gap: 2,
                        radius: 10,
                        fill: fill,
                        border: (1, theme.Border)))
                    {
                        // A column below zero leaves the tile for the grid to place.
                        if (column < 0)
                            tile.CellSpan(columnSpan, rowSpan);
                        else
                            tile.Cell(column, row, columnSpan, rowSpan);
                        ui.Text(
                            GridTileNames[i],
                            key: 1,
                            fontSize: Look.Caption,
                            textColor: theme.Readable(theme.MutedText, fill));
                        float valueSize = big && !ui.Below(Wide) ? Look.Heading : Look.Body;
                        ui.Text(TileValues[i], key: 2, fontSize: valueSize, bold: true);
                    }
                }
            }
        }
    }

    private static readonly string[] TileValues = ["$48,210", "12,904", "1,318", "42", "99.98%", "860"];

    // Wrapping: tags flow onto more lines as the box narrows.
    private void WrapCard(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        using (Card(ui, key, "Wrapping",
            "Children that don't fit flow onto the next line. Drag to change the width of the box, "
            + "and the tags move between lines."))
        {
            // The row spans the card; its width, as last laid out, caps the box so it never spills out of the card.
            using (ui.Row(
                key: "layout.wrap.room",
                fillWidth: true,
                gap: 16,
                alignItems: Align.Center).OnResize(new Msg(Act.LayoutRoom)))
            {
                ui.Slider(_wrapWidth, new Msg(Act.WrapWidth), key: 1, label: "Width", width: 320);
                Span<char> buffer = stackalloc char[24];
                ui.Text(
                    Format(buffer, $"{WrapShown:0} px wide"),
                    key: 2,
                    fontSize: Look.Small,
                    textColor: theme.MutedText);
            }
            using (ui.Row(
                key: 2,
                role: Role.Group,
                label: "Tags",
                width: WrapShown,
                padding: 14,
                wrapItems: true,
                radius: Look.ControlRadius,
                fill: StageFill(theme),
                border: (1, theme.Accent.WithAlpha(0.35f))).Gap(8, 8))
            {
                for (int i = 0; i < Tags.Length; i++)
                {
                    ui.Text(
                        Tags[i],
                        key: i + 1,
                        padding: (12, 6),
                        fontSize: Look.Small,
                        radius: 99,
                        fill: theme.Surface,
                        border: (1, theme.Border));
                }
            }
        }
    }

    // Splitters: a sidebar beside two panes stacked one above the other, each divider dragged or moved with the keys.
    private void SplitCard(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        using (Card(ui, key, "Splitters",
            "Drag a divider, or Tab to it and use the arrow keys (Shift for one pixel), Home and End. "
            + "Each pane keeps to its minimum."))
        {
            using (ui.Column(
                key: 1,
                fillWidth: true,
                height: 300,
                radius: Look.ControlRadius,
                border: (1, theme.Border),
                clip: true))
            using (ui.Split(_splitSide, new Msg(Act.Split), key: 1, label: "Sidebar and content"))
            {
                ColorF sidebarFill = theme.Accent.WithAlpha(theme.IsDark ? 0.10f : 0.06f);
                Pane(ui, 1, "Sidebar", Shown(_splitSide), "wide", sidebarFill);
                using (ui.Column(key: 2, grow: true, fillHeight: true))
                using (ui.Split(
                    _splitStack,
                    new Msg(Act.Split),
                    key: 1,
                    label: "Top and bottom").Direction(Axis.Column))
                {
                    Pane(ui, 1, "Top", Shown(_splitStack), "tall", StageFill(theme));
                    Pane(ui, 2, "Bottom", -1, "", theme.Surface);
                }
            }
        }
    }

    // Before its first layout a split has shown nothing: its position is what it will show.
    private static float Shown(SplitState split) => split.Shown > 0 ? split.Shown : split.Position;

    private static void Pane(Ui<Command> ui, int key, string name, float size, string unit, ColorF fill)
    {
        Theme theme = ui.Theme;
        using (ui.Column(key: key, grow: true, fillWidth: true, fillHeight: true, padding: 16, gap: 4, fill: fill))
        {
            ui.Text(name, key: 1, bold: true);
            Span<char> buffer = stackalloc char[24];
            ReadOnlySpan<char> text = size < 0 ? "Takes the rest" : Format(buffer, $"{size:0} px {unit}");
            ui.Text(text, key: 2, fontSize: Look.Small, textColor: theme.MutedText);
        }
    }

    // Scrolling: a column that scrolls down, and a row of cards that scrolls sideways, each with overlay bars.
    private void ScrollCard(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        using (Card(ui, key, "Scrolling",
            "Scroll runs on the render thread, so the app isn't called while it moves. Wheel, drag the bars, "
            + "or click a track to page."))
        {
            using (ui.Column(
                key: 1,
                role: Role.Group,
                label: "Release notes",
                fillWidth: true,
                height: 150,
                radius: Look.ControlRadius,
                fill: StageFill(theme),
                border: (1, theme.Border),
                scroll: ScrollMode.Vertical,
                scrollbars: true))
            using (ui.Column(key: 1, fillWidth: true, padding: 14, gap: 10))
            {
                for (int i = 0; i < Notes.Length; i++)
                {
                    using (ui.Row(key: i + 1, gap: 10, alignItems: Align.Start))
                    {
                        // The bullet moved down 7 px to sit on the first line's middle.
                        ui.Box(key: 1, role: Role.Decoration, size: 6, radius: 3, fill: theme.Accent).Translate(0, 7);
                        ui.Text(Notes[i], key: 2, grow: true, fontSize: Look.Small, wrap: true, lineHeight: 1.4f);
                    }
                }
            }
            using (ui.Row(
                key: 2,
                role: Role.Group,
                label: "Colours",
                fillWidth: true,
                height: 112,
                gap: 10,
                padding: new Edges(0, 0, 0, 12),
                scroll: ScrollMode.Horizontal,
                scrollbars: true))
            {
                for (int i = 0; i < 12; i++)
                {
                    ColorF from = Look.Accents[i % Look.Accents.Length].ReadableOn(ColorF.White);
                    ColorF to = Look.Partner(i % Look.Accents.Length).ReadableOn(ColorF.White);
                    // Four angles in turn: 90, 120, 150 and 180 degrees.
                    float angle = 90 + (30 * (i % 4));
                    using (ui.Column(
                        key: i + 1,
                        role: Role.Decoration,
                        width: 132,
                        height: 96,
                        padding: 12,
                        justify: Justify.End,
                        radius: 12).LinearGradient(from, to, angle))
                        ui.Text(
                            Look.AccentNames[i % Look.AccentNames.Length],
                            key: 1,
                            bold: true,
                            textColor: ColorF.White);
                }
            }
        }
    }

    private static readonly string[] Notes =
    [
        "Tree rows slide out from under their folder as it opens, and tuck back as it shuts.",
        "Tables can scroll sideways, with the header following the columns.",
        "A resize in the middle of a frame no longer stops the render thread.",
        "Headless frames wait for the GPU when two are unfinished.",
        "Page transitions: fade, slide, push and zoom, each on its own spring.",
        "Text on a moving page draws with the glyphs it rests with, so nothing pops when it stops.",
        "Scrolled text stays on its box, and the search box draws its focus ring.",
        "The thumb of a scrolled list takes a press over an inner scroller.",
    ];

    // Absolute placement: a box placed by two sliders, and a badge pinned to an avatar's corner.
    private void PlaceCard(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        using (Card(ui, key, "Absolute placement",
            "Absolute(x, y) takes a child out of the flow and puts it at a point in its parent. "
            + "Move the box with the sliders."))
        {
            using (ui.Column(
                key: "layout.stage",
                role: Role.Group,
                label: "Placement",
                fillWidth: true,
                height: 220,
                radius: Look.ControlRadius,
                fill: StageFill(theme),
                border: (1, theme.Border),
                clip: true).OnResize(new Msg(Act.LayoutRoom)))
            {
                // A dotted grid, so the position reads: a 3 px dot every 46 px across and 44 px down.
                for (int row = 1; row < 5; row++)
                {
                    for (int column = 1; column * 46 < _stageWidth; column++)
                    {
                        ui.Box(
                            key: 100 + (row * 16) + column,
                            role: Role.Decoration,
                            size: 3,
                            radius: 1.5f,
                            fill: theme.MutedText.WithAlpha(0.25f),
                            absolute: ((column * 46) - 1.5f, (row * 44) - 1.5f));
                    }
                }
                using (ui.Column(
                    key: 1,
                    role: Role.Decoration,
                    size: 56,
                    center: true,
                    radius: 14,
                    absolute: (PlaceX, PlaceY))
                    .LinearGradient(theme.Accent, Look.Partner(_accent), 135)
                    .Shadow(0, 6, 16, theme.Accent.WithAlpha(0.35f)))
                    ui.Icon(Look.Move, key: 1, size: 22, textColor: theme.OnAccent);
                // An avatar with its badge pinned over the corner.
                using (ui.Column(
                    key: 2,
                    role: Role.Image,
                    label: "Avatar with 3 new messages",
                    size: 56,
                    absolute: (_stageWidth - 88, 136)))
                {
                    using (ui.Column(
                        key: 1,
                        size: 56,
                        center: true,
                        radius: 28,
                        fill: theme.RaisedSurface,
                        border: (1, theme.Border)))
                        ui.Text("AL", key: 1, bold: true, textColor: theme.MutedText);
                    using (ui.Column(
                        key: 2,
                        size: 22,
                        center: true,
                        radius: 11,
                        fill: theme.ErrorFill,
                        border: (2, theme.Surface),
                        absolute: (38, -4)))
                        ui.Text("3", key: 1, fontSize: Look.Caption, bold: true, textColor: ColorF.White);
                }
            }
            using (ui.Grid(
                key: 2,
                alignItems: Align.Center).Columns(Track.Px(20), Track.Fr(1), Track.Px(56)).Gap(10, 8))
            {
                Span<char> buffer = stackalloc char[16];
                ui.Text("x", key: 1, fontSize: Look.Small, textColor: theme.MutedText);
                ui.Slider(_placeX, new Msg(Act.Place), key: 2, label: "x", fillWidth: true);
                ui.Text(Format(buffer, $"{PlaceX:0} px"), key: 3, fontSize: Look.Small, textColor: theme.MutedText);
                ui.Text("y", key: 4, fontSize: Look.Small, textColor: theme.MutedText);
                ui.Slider(_placeY, new Msg(Act.Place), key: 5, label: "y", fillWidth: true);
                ui.Text(Format(buffer, $"{PlaceY:0} px"), key: 6, fontSize: Look.Small, textColor: theme.MutedText);
            }
        }
    }

    // Tabs, with the selected tab's panel under them.
    private void TabsCard(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        using (Card(ui, key, "Tabs",
            "Sections of one place, one shown at a time. The underline slides to the tab you pick."))
        {
            using (ui.Column(key: 1, gap: 0))
            {
                using (ui.Tabs(key: 1, label: "Project"))
                {
                    for (int i = 0; i < SectionTabs.Length; i++)
                        ui.Tab(_sectionTab == i, new Msg(Act.SectionTab, i), SectionTabs[i], key: i + 1);
                }
                ui.Box(key: 2, role: Role.Decoration, fillWidth: true, height: 1, fill: theme.Border);
            }
            // Keyed by the tab, so each tab's panel is an element of its own.
            using (ui.TabPanel(key: 10 + _sectionTab, label: SectionTabs[_sectionTab], gap: 10, minHeight: 120))
            {
                ui.Text(SectionTabs[_sectionTab], key: 1, fontSize: Look.Heading, bold: true);
                ui.Text(
                    TabTexts[_sectionTab],
                    key: 2,
                    wrap: true,
                    lineHeight: 1.45f,
                    fontSize: Look.Small,
                    textColor: theme.MutedText);
            }
        }
    }

    // An expander on its own, and an accordion that keeps one section open.
    private void DisclosureCard(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        using (Card(ui, key, "Expanders and accordions",
            "A header that opens and shuts what is under it. The body springs open, "
            + "and what follows slides to make room."))
        using (ui.Column(key: 1, gap: 14, animate: theme.Spring))
        {
            using (ui.Expander(_advanced, new Msg(Act.Expand), "Advanced settings", key: 1))
            {
                ui.Checkbox(_proxy, new Msg(Act.LayoutCheck, 0), "Use a proxy", key: 1);
                ui.Checkbox(_offline, new Msg(Act.LayoutCheck, 1), "Keep a copy for offline use", key: 2);
            }
            using (ui.Accordion(key: 2))
            {
                for (int i = 0; i < Questions.Length; i++)
                {
                    using (ui.Expander(_openQuestion == i, new Msg(Act.Question, i), Questions[i], key: i + 1))
                    {
                        ui.Text(
                            Answers[i],
                            key: 1,
                            wrap: true,
                            lineHeight: 1.45f,
                            fontSize: Look.Small,
                            textColor: theme.MutedText);
                    }
                }
            }
        }
    }

    /// <summary>A builder call, as it would be written, in a tinted strip.</summary>
    private static void Code(Ui<Command> ui, int key, ReadOnlySpan<char> code)
    {
        Theme theme = ui.Theme;
        using (ui.Row(
            key: key,
            padding: (12, 8),
            alignSelf: Align.Start,
            radius: 8,
            fill: StageFill(theme),
            border: (1, theme.Border)))
            ui.Text(code, key: 1, fontSize: Look.Small, textColor: theme.AccentText).Selectable();
    }

    // A faint wash for a stage, lighter in dark mode and darker in light.
    private static ColorF StageFill(Theme theme) =>
        theme.IsDark ? new ColorF(1, 1, 1, 0.03f) : new ColorF(0, 0, 0, 0.025f);

    // Formats into a buffer on the caller's stack, so a label that changes as a slider moves allocates nothing.
    // Text that doesn't fit is cut to the buffer.
    private static ReadOnlySpan<char> Format(
        Span<char> buffer,
        [System.Runtime.CompilerServices.InterpolatedStringHandlerArgument(nameof(buffer))]
        ref MemoryExtensions.TryWriteInterpolatedStringHandler text)
    {
        return MemoryExtensions.TryWrite(buffer, ref text, out int written) ? buffer[..written] : buffer;
    }

    private void UpdateLayout(Msg msg)
    {
        switch (msg.Action)
        {
            case Act.FlexDirection:
                _flexDirection = msg.Id;
                break;
            case Act.FlexJustify:
                _justify = msg.Id;
                break;
            case Act.FlexAlign:
                _align = msg.Id;
                break;
            case Act.GrowWeight:
                _grow[msg.Id] = (_grow[msg.Id] % 3) + 1; // 1, 2, 3, then back to 1
                break;
            case Act.GrowReset:
                Array.Fill(_grow, 1);
                break;
            case Act.LayoutRoom:
                if (Tree.TryGetLaidOutBounds("layout.stage", out RectF stage))
                    _stageWidth = stage.Width;
                if (Tree.TryGetLaidOutBounds("layout.wrap.room", out RectF room))
                    _wrapRoom = room.Width;
                break;
            case Act.GridPreset:
                _gridPreset = msg.Id;
                break;
            case Act.SectionTab:
                _sectionTab = msg.Id;
                break;
            case Act.Expand:
                _advanced = !_advanced;
                break;
            case Act.Question:
                _openQuestion = _openQuestion == msg.Id ? -1 : msg.Id;
                break;
            case Act.LayoutCheck when msg.Id == 0:
                _proxy = !_proxy;
                break;
            case Act.LayoutCheck:
                _offline = !_offline;
                break;
        }
    }
}
