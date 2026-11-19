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
        using (ui.Grid().Key(3).Columns(2).Gap(16).Begin())
        {
            GrowCard(ui, 1);
            GridCard(ui, 2);
        }
        WrapCard(ui, 4);
        SplitCard(ui, 5);
        using (ui.Grid().Key(6).Columns(2).Gap(16).Begin())
        {
            ScrollCard(ui, 1);
            PlaceCard(ui, 2);
        }
        using (ui.Grid().Key(7).Columns(2).Gap(16).Begin())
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
            using (ui.Row().Key(1).Gap(16).WrapItems().AlignItems(Align.Center).Begin())
            {
                using (ui.Segmented().Key(1).Label("Direction").Begin())
                {
                    for (int i = 0; i < Directions.Length; i++)
                        ui.Segment(_flexDirection == i, new Msg(Act.FlexDirection, i), Directions[i]).Key(i + 1);
                }
                using (ui.Segmented().Key(2).Label("Justify").Begin())
                {
                    for (int i = 0; i < Justifies.Length; i++)
                        ui.Segment(_justify == i, new Msg(Act.FlexJustify, i), Justifies[i]).Key(i + 1);
                }
                using (ui.Segmented().Key(3).Label("Align").Begin())
                {
                    for (int i = 0; i < Aligns.Length; i++)
                        ui.Segment(_align == i, new Msg(Act.FlexAlign, i), Aligns[i]).Key(i + 1);
                }
                using (ui.Row().Key(4).Gap(10).AlignItems(Align.Center).Begin())
                {
                    ui.Text("Gap").Key(1).FontSize(Look.Small).TextColor(theme.MutedText);
                    ui.Slider(_flexGap, new Msg(Act.FlexGap)).Key(2).Label("Gap").Width(140);
                    Span<char> buffer = stackalloc char[16];
                    ui.Text(Format(buffer, $"{_flexGap.Value:0} px")).Key(3)
                        .Width(40).FontSize(Look.Small).TextColor(theme.MutedText);
                }
            }

            bool row = _flexDirection == 0;
            bool stretch = _align == 0;
            ColorF partner = Look.Partner(_accent);
            using (ui.Box().Key(2).Role(Role.Group).Label("Stage")
                .FillWidth().Height(row ? 260 : 300).Padding(16)
                .Direction(row ? Axis.Row : Axis.Column).Justify((Justify)_justify).AlignItems((Align)_align)
                .Gap(_flexGap.Value)
                .Radius(Look.ControlRadius).Fill(StageFill(theme)).Border(1, theme.Border).Clip()
                .Begin())
            {
                ReadOnlySpan<(float W, float H)> sizes = [(64, 48), (110, 80), (56, 104), (88, 60)];
                for (int i = 0; i < sizes.Length; i++)
                {
                    // Each box a step further from the accent towards its partner.
                    ColorF from = theme.Accent.Mix(partner, 0.2f * i).ReadableOn(theme.OnAccent);
                    ColorF to = partner.Mix(theme.Accent, 0.2f * i).ReadableOn(theme.OnAccent);
                    Element<Command> box = ui.Box().Key(i + 1).Role(Role.Decoration)
                        .Center()
                        .Radius(10).LinearGradient(from, to, 135);
                    // In a column the boxes are half as tall, so all four and the widest gap fit the stage.
                    // Stretched, a box keeps only its length along the axis and fills the stage across it.
                    float height = row ? sizes[i].H : sizes[i].H * 0.5f;
                    if (!stretch)
                        box.Size(sizes[i].W, height);
                    else if (row)
                        box.Width(sizes[i].W);
                    else
                        box.Height(height);
                    using (box.Begin())
                        ui.Text(Digits.AsSpan(i, 1)).Key(1).Bold().TextColor(theme.OnAccent);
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
            using (ui.Row().Key(1).FillWidth().Height(88).Gap(8).Begin())
            {
                for (int i = 0; i < _grow.Length; i++)
                {
                    string text = GrowLabels[_grow[i] - 1];
                    // The heavier the weight, the stronger the tint.
                    int weight = _grow[i];
                    float alpha = theme.IsDark ? 0.14f + (0.08f * weight) : 0.08f + (0.06f * weight);
                    float hoverAlpha = theme.IsDark ? 0.20f + (0.08f * weight) : 0.12f + (0.06f * weight);
                    using (ui.Column().Key(i + 1).Role(Role.Button).Label(text)
                        .Grow(weight).FillHeight().Center().Gap(2)
                        .Radius(10).Fill(theme.Accent.WithAlpha(alpha)).HoverFill(theme.Accent.WithAlpha(hoverAlpha))
                        .PressedFill(theme.Accent.WithAlpha(0.40f))
                        .OnClick(new Msg(Act.GrowWeight, i))
                        .Begin())
                    {
                        ui.Text(text).Key(1).Role(Role.Decoration).FontSize(Look.Small).Bold().TextColor(theme.Text);
                    }
                }
                using (ui.Column().Key(9).Role(Role.Decoration)
                    .Width(72).FillHeight().Center()
                    .Radius(10).Border(1, theme.FieldBorder)
                    .Begin())
                    ui.Text("72 px").Key(1).FontSize(Look.Small).TextColor(theme.MutedText);
            }
            using (ui.Row().Key(2).Gap(8).AlignItems(Align.Center).Begin())
            {
                bool even = _grow[0] == 1 && _grow[1] == 1 && _grow[2] == 1;
                ui.Button(new Msg(Act.GrowReset), "Even them out").Key(1).Disabled(even);
                ui.Text("Weights go 1, 2, 3, then back to 1.").Key(2)
                    .Wrap().FontSize(Look.Small).TextColor(theme.MutedText);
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
            using (ui.Segmented().Key(1).Label("Grid layout").AlignSelf(Align.Start).Begin())
            {
                for (int i = 0; i < GridPresets.Length; i++)
                    ui.Segment(_gridPreset == i, new Msg(Act.GridPreset, i), GridPresets[i]).Key(i + 1);
            }
            (int Column, int Row, int ColumnSpan, int RowSpan)[] cells = GridCells[_gridPreset];
            ColorF firstFill = theme.Accent.WithAlpha(theme.IsDark ? 0.30f : 0.16f);
            using (ui.Grid().Key(2).Role(Role.Group).Label("Tiles")
                .Columns(4).Rows(Track.Px(64), Track.Px(64), Track.Px(64)).Gap(8)
                .Begin())
            {
                for (int i = 0; i < cells.Length; i++)
                {
                    (int column, int row, int columnSpan, int rowSpan) = cells[i];
                    // A tile of three cells or more has room for its value in the heading size.
                    bool big = columnSpan * rowSpan >= 3;
                    Element<Command> tile = ui.Column().Key(i + 1);
                    // A column below zero leaves the tile for the grid to place.
                    tile = column < 0
                        ? tile.CellSpan(columnSpan, rowSpan)
                        : tile.Cell(column, row, columnSpan, rowSpan);
                    ColorF fill = i == 0 ? firstFill : StageFill(theme);
                    using (tile.Role(Role.Decoration)
                        .Padding(ui.ByWidth(Wide, 6, 10), 8).Gap(2)
                        .Radius(10).Fill(fill).Border(1, theme.Border)
                        .Begin())
                    {
                        ui.Text(GridTileNames[i]).Key(1)
                            .FontSize(Look.Caption).TextColor(theme.Readable(theme.MutedText, fill));
                        float valueSize = big && !ui.Below(Wide) ? Look.Heading : Look.Body;
                        ui.Text(TileValues[i]).Key(2).FontSize(valueSize).Bold();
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
            using (ui.Row().Key("layout.wrap.room")
                .FillWidth().Gap(16).AlignItems(Align.Center)
                .OnResize(new Msg(Act.LayoutRoom))
                .Begin())
            {
                ui.Slider(_wrapWidth, new Msg(Act.WrapWidth)).Key(1).Label("Width").Width(320);
                Span<char> buffer = stackalloc char[24];
                ui.Text(Format(buffer, $"{WrapShown:0} px wide")).Key(2).FontSize(Look.Small)
                    .TextColor(theme.MutedText);
            }
            using (ui.Row().Key(2).Role(Role.Group).Label("Tags")
                .Width(WrapShown).Padding(14).Gap(8, 8).WrapItems()
                .Radius(Look.ControlRadius).Fill(StageFill(theme)).Border(1, theme.Accent.WithAlpha(0.35f))
                .Begin())
            {
                for (int i = 0; i < Tags.Length; i++)
                {
                    ui.Text(Tags[i]).Key(i + 1)
                        .Padding(12, 6)
                        .FontSize(Look.Small).Radius(99).Fill(theme.Surface).Border(1, theme.Border);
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
            using (ui.Column().Key(1)
                .FillWidth().Height(300)
                .Radius(Look.ControlRadius).Border(1, theme.Border).Clip()
                .Begin())
            using (ui.Split(_splitSide, new Msg(Act.Split)).Key(1).Label("Sidebar and content").Begin())
            {
                ColorF sidebarFill = theme.Accent.WithAlpha(theme.IsDark ? 0.10f : 0.06f);
                Pane(ui, 1, "Sidebar", Shown(_splitSide), "wide", sidebarFill);
                using (ui.Column().Key(2).Grow().FillHeight().Begin())
                using (ui.Split(_splitStack, new Msg(Act.Split)).Key(1)
                    .Label("Top and bottom").Direction(Axis.Column)
                    .Begin())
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
        using (ui.Column().Key(key).Grow().FillWidth().FillHeight().Padding(16).Gap(4).Fill(fill).Begin())
        {
            ui.Text(name).Key(1).Bold();
            Span<char> buffer = stackalloc char[24];
            ReadOnlySpan<char> text = size < 0 ? "Takes the rest" : Format(buffer, $"{size:0} px {unit}");
            ui.Text(text).Key(2).FontSize(Look.Small).TextColor(theme.MutedText);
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
            using (ui.Column().Key(1).Role(Role.Group).Label("Release notes")
                .FillWidth().Height(150)
                .Radius(Look.ControlRadius).Fill(StageFill(theme)).Border(1, theme.Border)
                .Scroll().Scrollbars()
                .Begin())
            using (ui.Column().Key(1).FillWidth().Padding(14).Gap(10).Begin())
            {
                for (int i = 0; i < Notes.Length; i++)
                {
                    using (ui.Row().Key(i + 1).Gap(10).AlignItems(Align.Start).Begin())
                    {
                        // The bullet moved down 7 px to sit on the first line's middle.
                        ui.Box().Key(1).Role(Role.Decoration).Size(6, 6).Radius(3).Fill(theme.Accent).Translate(0, 7);
                        ui.Text(Notes[i]).Key(2).Grow().FontSize(Look.Small).Wrap().LineHeight(1.4f);
                    }
                }
            }
            using (ui.Row().Key(2).Role(Role.Group).Label("Colours")
                .FillWidth().Height(112).Gap(10).Padding(new Edges(0, 0, 0, 12))
                .Scroll(ScrollMode.Horizontal).Scrollbars()
                .Begin())
            {
                for (int i = 0; i < 12; i++)
                {
                    ColorF from = Look.Accents[i % Look.Accents.Length].ReadableOn(ColorF.White);
                    ColorF to = Look.Partner(i % Look.Accents.Length).ReadableOn(ColorF.White);
                    // Four angles in turn: 90, 120, 150 and 180 degrees.
                    float angle = 90 + (30 * (i % 4));
                    using (ui.Column().Key(i + 1).Role(Role.Decoration)
                        .Size(132, 96).Padding(12).Justify(Justify.End)
                        .Radius(12).LinearGradient(from, to, angle)
                        .Begin())
                        ui.Text(Look.AccentNames[i % Look.AccentNames.Length]).Key(1).Bold().TextColor(ColorF.White);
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
            using (ui.Box().Key("layout.stage").Role(Role.Group).Label("Placement")
                .FillWidth().Height(220)
                .Radius(Look.ControlRadius).Fill(StageFill(theme)).Border(1, theme.Border).Clip()
                .OnResize(new Msg(Act.LayoutRoom))
                .Begin())
            {
                // A dotted grid, so the position reads: a 3 px dot every 46 px across and 44 px down.
                for (int row = 1; row < 5; row++)
                {
                    for (int column = 1; column * 46 < _stageWidth; column++)
                    {
                        ui.Box().Key(100 + (row * 16) + column).Role(Role.Decoration)
                            .Absolute((column * 46) - 1.5f, (row * 44) - 1.5f).Size(3, 3)
                            .Radius(1.5f).Fill(theme.MutedText.WithAlpha(0.25f));
                    }
                }
                using (ui.Box().Key(1).Role(Role.Decoration)
                    .Absolute(PlaceX, PlaceY).Size(56, 56).Center()
                    .Radius(14).LinearGradient(theme.Accent, Look.Partner(_accent), 135)
                    .Shadow(0, 6, 16, theme.Accent.WithAlpha(0.35f))
                    .Begin())
                    ui.Icon(Look.Move).Key(1).Size(22, 22).TextColor(theme.OnAccent);
                // An avatar with its badge pinned over the corner.
                using (ui.Box().Key(2).Role(Role.Image).Label("Avatar with 3 new messages")
                    .Absolute(_stageWidth - 88, 136).Size(56, 56)
                    .Begin())
                {
                    using (ui.Box().Key(1)
                        .Size(56, 56).Center()
                        .Radius(28).Fill(theme.RaisedSurface).Border(1, theme.Border)
                        .Begin())
                        ui.Text("AL").Key(1).Bold().TextColor(theme.MutedText);
                    using (ui.Box().Key(2)
                        .Absolute(38, -4).Size(22, 22).Center()
                        .Radius(11).Fill(theme.ErrorFill).Border(2, theme.Surface)
                        .Begin())
                        ui.Text("3").Key(1).FontSize(Look.Caption).Bold().TextColor(ColorF.White);
                }
            }
            using (ui.Grid().Key(2)
                .Columns(Track.Px(20), Track.Fr(1), Track.Px(56)).Gap(10, 8).AlignItems(Align.Center)
                .Begin())
            {
                Span<char> buffer = stackalloc char[16];
                ui.Text("x").Key(1).FontSize(Look.Small).TextColor(theme.MutedText);
                ui.Slider(_placeX, new Msg(Act.Place)).Key(2).Label("x").FillWidth();
                ui.Text(Format(buffer, $"{PlaceX:0} px")).Key(3).FontSize(Look.Small).TextColor(theme.MutedText);
                ui.Text("y").Key(4).FontSize(Look.Small).TextColor(theme.MutedText);
                ui.Slider(_placeY, new Msg(Act.Place)).Key(5).Label("y").FillWidth();
                ui.Text(Format(buffer, $"{PlaceY:0} px")).Key(6).FontSize(Look.Small).TextColor(theme.MutedText);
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
            using (ui.Column().Key(1).Gap(0).Begin())
            {
                using (ui.Tabs().Key(1).Label("Project").Begin())
                {
                    for (int i = 0; i < SectionTabs.Length; i++)
                        ui.Tab(_sectionTab == i, new Msg(Act.SectionTab, i), SectionTabs[i]).Key(i + 1);
                }
                ui.Box().Key(2).Role(Role.Decoration).FillWidth().Height(1).Fill(theme.Border);
            }
            // Keyed by the tab, so each tab's panel is an element of its own.
            using (ui.TabPanel().Key(10 + _sectionTab).Label(SectionTabs[_sectionTab]).Gap(10).MinHeight(120).Begin())
            {
                ui.Text(SectionTabs[_sectionTab]).Key(1).FontSize(Look.Heading).Bold();
                ui.Text(TabTexts[_sectionTab]).Key(2)
                    .Wrap().LineHeight(1.45f).FontSize(Look.Small).TextColor(theme.MutedText);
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
        using (ui.Column().Key(1).Gap(14).Animate(theme.Spring).Begin())
        {
            using (ui.Expander(_advanced, new Msg(Act.Expand), "Advanced settings").Key(1).Begin())
            {
                ui.Checkbox(_proxy, new Msg(Act.LayoutCheck, 0), "Use a proxy").Key(1);
                ui.Checkbox(_offline, new Msg(Act.LayoutCheck, 1), "Keep a copy for offline use").Key(2);
            }
            using (ui.Accordion().Key(2).Begin())
            {
                for (int i = 0; i < Questions.Length; i++)
                {
                    using (ui.Expander(_openQuestion == i, new Msg(Act.Question, i), Questions[i]).Key(i + 1).Begin())
                    {
                        ui.Text(Answers[i]).Key(1)
                            .Wrap().LineHeight(1.45f).FontSize(Look.Small).TextColor(theme.MutedText);
                    }
                }
            }
        }
    }

    /// <summary>A builder call, as it would be written, in a tinted strip.</summary>
    private static void Code(Ui<Command> ui, int key, ReadOnlySpan<char> code)
    {
        Theme theme = ui.Theme;
        using (ui.Row().Key(key)
            .Padding(12, 8).AlignSelf(Align.Start)
            .Radius(8).Fill(StageFill(theme)).Border(1, theme.Border)
            .Begin())
            ui.Text(code).Key(1).FontSize(Look.Small).TextColor(theme.AccentText).Selectable();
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
