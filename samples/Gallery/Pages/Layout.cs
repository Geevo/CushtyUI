// Layout: rows and columns with their gaps and alignment, growth, wrapping, the grid, splitters, scrolling,
// absolute placement, tabs, expanders and accordions. Every stage is live: change a setting and the boxes spring to
// their places.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.UI;

public sealed partial class LayoutPage(GalleryApp app) : GalleryView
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

    private readonly GalleryApp _app = app;
    private int _direction;
    private int _justify;
    private int _align = 2;
    private readonly SliderState _gap = new(0, 40, 12, step: 1);
    private readonly SliderState _wrapWidth = new(220, 920, 560, step: 1);
    private readonly int[] _grow = [1, 2, 1];
    private int _gridPreset;
    private readonly SplitState _splitSide = new(220, 140, 260);
    private readonly SplitState _splitStack = new(150, 70, 70);
    private readonly SliderState _placeX = new(0, 100, 15, step: 1);
    private readonly SliderState _placeY = new(0, 100, 25, step: 1);
    private float _stageWidth = 400;
    private float _wrapRoom = 900;
    private int _tab;

    private float WrapShown => MathF.Min(_wrapWidth.Value, _wrapRoom);
    // The sliders go from 0 to 100 percent of the room the 56 px box has to move in the stage, 220 px tall.
    private float PlaceX => MathF.Round(_placeX.Value / 100 * MathF.Max(0, _stageWidth - 56));
    private float PlaceY => MathF.Round(_placeY.Value / 100 * (220 - 56));
    private bool _advanced;
    private bool _proxy = true;
    private bool _offline;
    private int _openQuestion = 0;

    protected override void Render()
    {
        Header("COMPONENTS", "Layout",
            "Rows and columns that space, align, grow and wrap their children, the grid, splitters, scrolling, "
            + "absolute placement, tabs and expanders. Change a setting and the boxes spring to their new places.");
        FlexCard(2);
        using (Grid().Gap(16).Columns(2))
        {
            GrowCard(1);
            GridCard(2);
        }

        WrapCard(4);
        SplitCard(5);
        using (Grid().Gap(16).Columns(2))
        {
            ScrollCard(1);
            PlaceCard(2);
        }

        using (Grid().Gap(16).Columns(2))
        {
            TabsCard(1);
            DisclosureCard(2);
        }
    }

    // Rows and columns: direction, justify, align and gap, with the builder that makes what is shown.
    private void FlexCard(int key)
    {
        using (Card(key, "Rows and columns",
            "A row or a column lays its children out along one axis. Justify spreads them along it, "
            + "align places them across it, and the gap spaces them."))
        {
            using (Row().Gap(16).ItemsCenter().WrapItems())
            {
                using (Segmented(label: "Direction"))
                {
                    for (int i = 0; i < Directions.Length; i++)
                    {
                        Segment(_direction == i, PickDirectionCommand(i), Directions[i], id: i + 1);
                    }
                }

                using (Segmented(label: "Justify"))
                {
                    for (int i = 0; i < Justifies.Length; i++)
                    {
                        Segment(_justify == i, PickJustifyCommand(i), Justifies[i], id: i + 1);
                    }
                }

                using (Segmented(label: "Align"))
                {
                    for (int i = 0; i < Aligns.Length; i++)
                    {
                        Segment(_align == i, PickAlignCommand(i), Aligns[i], id: i + 1);
                    }
                }

                using (Row().Gap(10).ItemsCenter())
                {
                    Text("Gap").FontSize(Look.Small).TextColor(Colors.MutedText);
                    Slider(_gap, label: "Gap").Width(140);
                    Text($"{_gap.Value:0} px")
                        .Width(40)
                        .FontSize(Look.Small).TextColor(Colors.MutedText);
                }
            }

            bool row = _direction == 0;
            bool stretch = _align == 0;
            ColorF partner = Look.Partner(_app.Accent);
            using (Column(role: Role.Group, label: "Stage")
                .Height(row ? 260 : 300).FillWidth().Pad(16).Gap(_gap.Value).AlignItems((Align)_align)
                .Justify((Justify)_justify)
                .Fill(StageFill()).Radius(Look.ControlRadius).Border(1, Colors.Border).Clip()
                .Direction(row ? Axis.Row : Axis.Column))
            {
                ReadOnlySpan<(float W, float H)> sizes = [(64, 48), (110, 80), (56, 104), (88, 60)];
                for (int i = 0; i < sizes.Length; i++)
                {
                    // Each box a step further from the accent towards its partner.
                    ColorF from = Colors.Accent.Mix(partner, 0.2f * i).ReadableOn(Colors.OnAccent);
                    ColorF to = partner.Mix(Colors.Accent, 0.2f * i).ReadableOn(Colors.OnAccent);
                    using (Element<Command> box = Column(id: i + 1, role: Role.Decoration)
                        .Center()
                        .Radius(10).LinearGradient(from, to, 135))
                    {
                        // In a column the boxes are half as tall, so all four and the widest gap fit the stage.
                        // Stretched, a box keeps only its length along the axis and fills the stage across it.
                        float height = row ? sizes[i].H : sizes[i].H * 0.5f;
                        if (!stretch)
                        {
                            box.Size(sizes[i].W, height);
                        }
                        else if (row)
                        {
                            box.Width(sizes[i].W);
                        }
                        else
                        {
                            box.Height(height);
                        }

                        Text(Digits.AsSpan(i, 1)).Bold().TextColor(Colors.OnAccent);
                    }
                }
            }

            ReadOnlySpan<char> call = Format(
                $"ui.{Directions[_direction]}().Justify(Justify.{JustifyNames[_justify]})"
                + $".AlignItems(Align.{AlignNames[_align]}).Gap({_gap.Value:0})");
            Code(3, call);
        }
    }

    // Growth: children share the space left over by their weights. Click one to change its weight.
    private void GrowCard(int key)
    {
        using (Card(key, "Growth",
            "Children with Grow share what is left of the row by their weights. Click a box to change its weight. "
            + "The last box has a fixed width."))
        {
            using (Row().Height(88).FillWidth().Gap(8))
            {
                for (int i = 0; i < _grow.Length; i++)
                {
                    string text = GrowLabels[_grow[i] - 1];
                    // The heavier the weight, the stronger the tint.
                    int weight = _grow[i];
                    float alpha = Colors.IsDark ? 0.14f + (0.08f * weight) : 0.08f + (0.06f * weight);
                    float hoverAlpha = Colors.IsDark ? 0.20f + (0.08f * weight) : 0.12f + (0.06f * weight);
                    using (Column(id: i + 1, role: Role.Button, label: text)
                        .FillHeight().Gap(2).Center()
                        .Fill(Colors.Accent.WithAlpha(alpha)).HoverFill(Colors.Accent.WithAlpha(hoverAlpha))
                        .PressedFill(Colors.Accent.WithAlpha(0.40f)).Radius(10)
                        .OnClick(CycleWeightCommand(i)).Grow(weight))
                    {
                        Text(text, role: Role.Decoration).FontSize(Look.Small).Bold().TextColor(Colors.Text);
                    }
                }

                using (Column(role: Role.Decoration)
                    .Width(72).FillHeight().Center()
                    .Radius(10).Border(1, Colors.FieldBorder))
                {
                    Text("72 px").FontSize(Look.Small).TextColor(Colors.MutedText);
                }
            }

            using (Row().Gap(8).ItemsCenter())
            {
                bool even = _grow[0] == 1 && _grow[1] == 1 && _grow[2] == 1;
                Button(EvenWeightsCommand, "Even them out").Disabled(even);
                Text("Weights go 1, 2, 3, then back to 1.")
                    .FontSize(Look.Small).TextColor(Colors.MutedText).Wrap();
            }
        }
    }

    // The grid: tracks, and cells that span them. A preset moves the tiles between cells.
    private void GridCard(int key)
    {
        using (Card(key, "Grid",
            "Column and row tracks, and children that span cells. "
            + "Pick a layout and the tiles move to their new cells."))
        {
            using (Segmented(label: "Grid layout").SelfStart())
            {
                for (int i = 0; i < GridPresets.Length; i++)
                {
                    Segment(_gridPreset == i, PickGridCommand(i), GridPresets[i], id: i + 1);
                }
            }

            (int Column, int Row, int ColumnSpan, int RowSpan)[] cells = GridCells[_gridPreset];
            ColorF firstFill = Colors.Accent.WithAlpha(Colors.IsDark ? 0.30f : 0.16f);
            using (Grid(role: Role.Group, label: "Tiles")
                .Gap(8).Columns(4).Rows(Track.Px(64), Track.Px(64), Track.Px(64)))
            {
                for (int i = 0; i < cells.Length; i++)
                {
                    (int column, int row, int columnSpan, int rowSpan) = cells[i];
                    // A tile of three cells or more has room for its value in the heading size.
                    bool big = columnSpan * rowSpan >= 3;
                    ColorF fill = i == 0 ? firstFill : StageFill();
                    float sides = ByWidth(GalleryApp.Wide, 6, 10);
                    using (Element<Command> tile = Column(id: i + 1, role: Role.Decoration)
                        .Pad(sides, 8).Gap(2)
                        .Fill(fill).Radius(10).Border(1, Colors.Border))
                    {
                        // A column below zero leaves the tile for the grid to place.
                        if (column < 0)
                        {
                            tile.CellSpan(columnSpan, rowSpan);
                        }
                        else
                        {
                            tile.Cell(column, row, columnSpan, rowSpan);
                        }

                        Text(GridTileNames[i])
                            .FontSize(Look.Caption).TextColor(Colors.Readable(Colors.MutedText, fill));
                        float valueSize = big && !Below(GalleryApp.Wide) ? Look.Heading : Look.Body;
                        Text(TileValues[i]).FontSize(valueSize).Bold();
                    }
                }
            }
        }
    }

    private static readonly string[] TileValues = ["$48,210", "12,904", "1,318", "42", "99.98%", "860"];

    // Wrapping: tags flow onto more lines as the box narrows.
    private void WrapCard(int key)
    {
        using (Card(key, "Wrapping",
            "Children that don't fit flow onto the next line. Drag to change the width of the box, "
            + "and the tags move between lines."))
        {
            // The row spans the card; its width, as last laid out, caps the box so it never spills out of the card.
            using (Row(id: "layout.wrap.room")
                .FillWidth().Gap(16).ItemsCenter().OnResize(MeasureRoomCommand))
            {
                Slider(_wrapWidth, label: "Width").Width(320);
                Text($"{WrapShown:0} px wide").FontSize(Look.Small).TextColor(Colors.MutedText);
            }

            using (Row(role: Role.Group, label: "Tags")
                .Width(WrapShown).Pad(14).WrapItems()
                .Fill(StageFill()).Radius(Look.ControlRadius).Border(1, Colors.Accent.WithAlpha(0.35f)).Gap(8, 8))
            {
                for (int i = 0; i < Tags.Length; i++)
                {
                    Text(Tags[i], id: i + 1)
                        .Pad(12, 6)
                        .Fill(Colors.Surface).Radius(99).Border(1, Colors.Border).FontSize(Look.Small);
                }
            }
        }
    }

    // Splitters: a sidebar beside two panes stacked one above the other, each divider dragged or moved with the keys.
    private void SplitCard(int key)
    {
        using (Card(key, "Splitters",
            "Drag a divider, or Tab to it and use the arrow keys (Shift for one pixel), Home and End. "
            + "Each pane keeps to its minimum."))
        {
            using (Column().Height(300).FillWidth().Radius(Look.ControlRadius).Border(1, Colors.Border).Clip())
            using (Split(_splitSide, label: "Sidebar and content"))
            {
                ColorF sidebarFill = Colors.Accent.WithAlpha(Colors.IsDark ? 0.10f : 0.06f);
                Pane(1, "Sidebar", Shown(_splitSide), "wide", sidebarFill);
                using (Column().FillHeight().Grow())
                using (Split(_splitStack, label: "Top and bottom").Direction(Axis.Column))
                {
                    Pane(1, "Top", Shown(_splitStack), "tall", StageFill());
                    Pane(2, "Bottom", -1, "", Colors.Surface);
                }
            }
        }
    }

    // Before its first layout a split has shown nothing: its position is what it will show.
    private static float Shown(SplitState split) => split.Shown > 0 ? split.Shown : split.Position;

    private void Pane(int key, string name, float size, string unit, ColorF fill)
    {
        using (Column(id: key).FillWidth().FillHeight().Grow().Pad(16).Gap(4).Fill(fill))
        {
            Text(name).Bold();
            ReadOnlySpan<char> text = size < 0 ? "Takes the rest" : Format($"{size:0} px {unit}");
            Text(text).FontSize(Look.Small).TextColor(Colors.MutedText);
        }
    }

    // Scrolling: a column that scrolls down, and a row of cards that scrolls sideways, each with overlay bars.
    private void ScrollCard(int key)
    {
        using (Card(key, "Scrolling",
            "Scroll runs on the render thread, so the app isn't called while it moves. Wheel, drag the bars, "
            + "or click a track to page."))
        {
            using (Column(role: Role.Group, label: "Release notes")
                .Height(150).FillWidth().ScrollY().Scrollbars()
                .Fill(StageFill()).Radius(Look.ControlRadius).Border(1, Colors.Border))
            using (Column().FillWidth().Pad(14).Gap(10))
            {
                for (int i = 0; i < Notes.Length; i++)
                {
                    using (Row(id: i + 1).Gap(10).ItemsStart())
                    {
                        // The bullet moved down 7 px to sit on the first line's middle.
                        Box(role: Role.Decoration).Size(6).Fill(Colors.Accent).Radius(3).Translate(0, 7);
                        Text(Notes[i]).Grow().FontSize(Look.Small).Wrap().LineHeight(1.4f);
                    }
                }
            }

            using (Row(role: Role.Group, label: "Colours")
                .Height(112).FillWidth().Pad(0, 0, 0, 12).Gap(10).ScrollX()
                .Scrollbars())
            {
                for (int i = 0; i < 12; i++)
                {
                    ColorF from = Look.Accents[i % Look.Accents.Length].ReadableOn(ColorF.White);
                    ColorF to = Look.Partner(i % Look.Accents.Length).ReadableOn(ColorF.White);
                    // Four angles in turn: 90, 120, 150 and 180 degrees.
                    float angle = 90 + (30 * (i % 4));
                    using (Column(id: i + 1, role: Role.Decoration)
                        .Width(132).Height(96).Pad(12).Justify(Justify.End)
                        .Radius(12).LinearGradient(from, to, angle))
                    {
                        Text(Look.AccentNames[i % Look.AccentNames.Length]).Bold().TextColor(ColorF.White);
                    }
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
    private void PlaceCard(int key)
    {
        using (Card(key, "Absolute placement",
            "Absolute(x, y) takes a child out of the flow and puts it at a point in its parent. "
            + "Move the box with the sliders."))
        {
            using (Column(id: "layout.stage", role: Role.Group, label: "Placement")
                .Height(220).FillWidth()
                .Fill(StageFill()).Radius(Look.ControlRadius).Border(1, Colors.Border).Clip()
                .OnResize(MeasureRoomCommand))
            {
                // A dotted grid, so the position reads: a 3 px dot every 46 px across and 44 px down.
                for (int row = 1; row < 5; row++)
                {
                    for (int column = 1; column * 46 < _stageWidth; column++)
                    {
                        Box(id: 100 + (row * 16) + column, role: Role.Decoration)
                            .Size(3).Absolute((column * 46) - 1.5f, (row * 44) - 1.5f)
                            .Fill(Colors.MutedText.WithAlpha(0.25f)).Radius(1.5f);
                    }
                }

                using (Column(role: Role.Decoration).Size(56).Center().Absolute(PlaceX, PlaceY).Radius(14)
                    .LinearGradient(Colors.Accent, Look.Partner(_app.Accent), 135)
                    .Shadow(0, 6, 16, Colors.Accent.WithAlpha(0.35f)))
                {
                    Icon(Look.Move).Size(22).TextColor(Colors.OnAccent);
                }

                // An avatar with its badge pinned over the corner.
                using (Column(role: Role.Image, label: "Avatar with 3 new messages")
                    .Size(56).Absolute(_stageWidth - 88, 136))
                {
                    using (Column()
                        .Size(56).Center()
                        .Fill(Colors.RaisedSurface).Radius(28).Border(1, Colors.Border))
                    {
                        Text("AL").Bold().TextColor(Colors.MutedText);
                    }

                    using (Column()
                        .Size(22).Center().Absolute(38, -4)
                        .Fill(Colors.ErrorFill).Radius(11).Border(2, Colors.Surface))
                    {
                        Text("3").FontSize(Look.Caption).Bold().TextColor(ColorF.White);
                    }
                }
            }

            using (Grid().ItemsCenter().Columns(Track.Px(20), Track.Fr(1), Track.Px(56)).Gap(10, 8))
            {
                Text("x").FontSize(Look.Small).TextColor(Colors.MutedText);
                Slider(_placeX, label: "x").FillWidth();
                Text($"{PlaceX:0} px").FontSize(Look.Small).TextColor(Colors.MutedText);
                Text("y").FontSize(Look.Small).TextColor(Colors.MutedText);
                Slider(_placeY, label: "y").FillWidth();
                Text($"{PlaceY:0} px").FontSize(Look.Small).TextColor(Colors.MutedText);
            }
        }
    }

    // Tabs, with the selected tab's panel under them.
    private void TabsCard(int key)
    {
        using (Card(key, "Tabs",
            "Sections of one place, one shown at a time. The underline slides to the tab you pick."))
        {
            using (Column().Gap(0))
            {
                using (Tabs(label: "Project"))
                {
                    for (int i = 0; i < SectionTabs.Length; i++)
                    {
                        Tab(_tab == i, PickTabCommand(i), SectionTabs[i], id: i + 1);
                    }
                }

                Box(role: Role.Decoration).Height(1).FillWidth().Fill(Colors.Border);
            }

            // Keyed by the tab, so each tab's panel is an element of its own.
            using (TabPanel(id: 10 + _tab, label: SectionTabs[_tab]).MinHeight(120).Gap(10))
            {
                Text(SectionTabs[_tab]).FontSize(Look.Heading).Bold();
                Text(TabTexts[_tab])
                    .FontSize(Look.Small).TextColor(Colors.MutedText).Wrap().LineHeight(1.45f);
            }
        }
    }

    // An expander on its own, and an accordion that keeps one section open.
    private void DisclosureCard(int key)
    {
        using (Card(key, "Expanders and accordions",
            "A header that opens and shuts what is under it. The body springs open, "
            + "and what follows slides to make room."))
        using (Column().Gap(14).Animate(Colors.Spring))
        {
            using (Expander(_advanced, ToggleAdvancedCommand, "Advanced settings"))
            {
                Checkbox(_proxy, ToggleProxyCommand, "Use a proxy");
                Checkbox(_offline, ToggleOfflineCommand, "Keep a copy for offline use");
            }

            using (Accordion())
            {
                for (int i = 0; i < Questions.Length; i++)
                {
                    using (Expander(_openQuestion == i, OpenQuestionCommand(i), Questions[i], id: i + 1))
                    {
                        Text(Answers[i])
                            .FontSize(Look.Small).TextColor(Colors.MutedText).Wrap().LineHeight(1.45f);
                    }
                }
            }
        }
    }

    /// <summary>A builder call, as it would be written, in a tinted strip.</summary>
    private void Code(int key, ReadOnlySpan<char> code)
    {
        using (Row(id: key)
            .Pad(12, 8).SelfStart()
            .Fill(StageFill()).Radius(8).Border(1, Colors.Border))
        {
            Text(code).FontSize(Look.Small).TextColor(Colors.AccentText).Selectable();
        }
    }

    [Command]
    private void PickDirection(int direction) => _direction = direction;

    [Command]
    private void PickJustify(int justify) => _justify = justify;

    [Command]
    private void PickAlign(int align) => _align = align;

    // 1, 2, 3, then back to 1.
    [Command]
    private void CycleWeight(int box) => _grow[box] = (_grow[box] % 3) + 1;

    [Command]
    private void EvenWeights() => Array.Fill(_grow, 1);

    // The stage or the wrapping row changed size: read their widths as laid out.
    [Command]
    private void MeasureRoom()
    {
        if (_app.Tree.TryGetLaidOutBounds("layout.stage", out RectF stage))
        {
            _stageWidth = stage.Width;
        }

        if (_app.Tree.TryGetLaidOutBounds("layout.wrap.room", out RectF room))
        {
            _wrapRoom = room.Width;
        }
    }

    [Command]
    private void PickGrid(int preset) => _gridPreset = preset;

    [Command]
    private void PickTab(int tab) => _tab = tab;

    [Command]
    private void ToggleAdvanced() => _advanced = !_advanced;

    // Opening a question closes the last; opening it again closes it.
    [Command]
    private void OpenQuestion(int question) => _openQuestion = _openQuestion == question ? -1 : question;

    [Command]
    private void ToggleProxy() => _proxy = !_proxy;

    [Command]
    private void ToggleOffline() => _offline = !_offline;
}
