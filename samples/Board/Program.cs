// Board: a sample. A retained element tree with flex layout, keyed reconciliation and
// typed messages; all motion (reflow, expand, switches, hover) runs on the render thread.
//
//   (no args)          interactive board
//   --grid <n>         stress mode: n clickable cells (rows of 25)
//   --bench <seconds>  post synthetic clicks through the real input path, then print a summary
//   --reduced-motion   start with reduced motion (R toggles)
//
// Keys: Space shuffle, A add, L toggle layout, R reduced motion, Esc quit.

using System.Diagnostics;
using GpuCs;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.UI;

int grid = 0;
double bench = 0;
bool reduced = false;
var pacing = GpuCs.Graphics.WebGpu.PresentPacing.Fifo;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--grid": grid = int.Parse(args[++i]); break;
        case "--bench": bench = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
        case "--reduced-motion": reduced = true; break;
        case "--immediate": pacing = GpuCs.Graphics.WebGpu.PresentPacing.Immediate; break;
    }
}

return DesktopHost.Run(new BoardApp(grid, bench, reduced), new DesktopOptions { Title = "gpu-cs · Board", Width = 1100, Height = 720, Pacing = pacing });

public enum Action : byte { None, Add, Shuffle, ToggleLayout, ToggleDensity, Expand, Switch, Remove, Cell, Pulse }

/// <summary>Typed, unmanaged message: clicks carry no closures and allocate nothing.</summary>
public readonly record struct Msg(Action Action, int Id = 0);

public struct Item
{
    public int Id;
    public ColorF Color;
    public bool On;
    public bool Expanded;
}

public sealed class BoardApp(int gridCells, double benchSeconds, bool reducedMotion) : UiApp<Msg>
{
    private static readonly ColorF[] Palette =
    [
        ColorF.FromRgb(0x4C8DFF), ColorF.FromRgb(0x2BD4A4), ColorF.FromRgb(0xFFB020), ColorF.FromRgb(0xB27CFF),
        ColorF.FromRgb(0xFF5C7A), ColorF.FromRgb(0x5CD6FF), ColorF.FromRgb(0xA3E048), ColorF.FromRgb(0xFF8A3D),
    ];

    private static readonly ColorF Card = ColorF.FromRgb(0x1F2028);
    private static readonly ColorF CardHover = ColorF.FromRgb(0x2A2C36);
    private static readonly ColorF Track = ColorF.FromRgb(0x3A3D4A);
    private static readonly ColorF Dim = ColorF.FromRgb(0x30323D);

    private readonly List<Item> _items = new(64);
    private readonly Random _rng = new(1234);
    private int _nextId;
    private bool _rowLayout;
    private bool _dense;

    // Grid stress mode.
    private bool[] _cells = [];
    private bool _pulse;

    // Bench.
    private double _benchEnd = double.PositiveInfinity, _nextStep = double.PositiveInfinity;
    private int _step;
    private bool _reported;
    private readonly SampleWindow _updateMs = new();

    protected override void Started(UiContext ui)
    {
        ui.ReducedMotion = reducedMotion;
        if (gridCells > 0) _cells = new bool[gridCells];
        for (int i = 0; i < 6; i++) AddItem(_items.Count);
        if (benchSeconds > 0)
        {
            _benchEnd = ui.Now + 0.5 + benchSeconds;
            _nextStep = ui.Now + 0.5;
            Console.WriteLine($"[bench] synthetic clicks every 150 ms for {benchSeconds:F1}s ({(gridCells > 0 ? $"grid of {gridCells}" : "board")})");
        }
    }

    private void AddItem(int at) =>
        _items.Insert(at, new Item { Id = _nextId, Color = Palette[_nextId++ % Palette.Length], On = _rng.Next(2) == 0 });

    private int IndexOf(int id)
    {
        for (int i = 0; i < _items.Count; i++) if (_items[i].Id == id) return i;
        return -1;
    }

    // Update ------------------------------------------------------------------------------------

    protected override void Update(UiContext ui, Msg msg)
    {
        switch (msg.Action)
        {
            case Action.Add:
                if (_items.Count < 12) AddItem(_rng.Next(_items.Count + 1));
                break;
            case Action.Shuffle:
                for (int i = _items.Count - 1; i > 0; i--)
                {
                    int j = _rng.Next(i + 1);
                    (_items[i], _items[j]) = (_items[j], _items[i]);
                }
                break;
            case Action.ToggleLayout: _rowLayout = !_rowLayout; break;
            case Action.ToggleDensity: _dense = !_dense; break;
            case Action.Expand or Action.Switch or Action.Remove:
                int index = IndexOf(msg.Id);
                if (index < 0) break;
                Item item = _items[index];
                if (msg.Action == Action.Remove) { _items.RemoveAt(index); break; }
                if (msg.Action == Action.Expand) item.Expanded = !item.Expanded;
                else item.On = !item.On;
                _items[index] = item;
                break;
            case Action.Cell:
                _cells[msg.Id] = !_cells[msg.Id];
                break;
            case Action.Pulse:
                _pulse = !_pulse;
                break;
        }
    }

    protected override void OnKeyDown(UiContext ui, in PlatformEvent ev)
    {
        switch (ev.Key)
        {
            case Keys.Escape: ui.Quit(); break;
            case Keys.Space: Dispatch(ui, new Msg(Action.Shuffle)); break;
            case 'a': Dispatch(ui, new Msg(Action.Add)); break;
            case 'l': Dispatch(ui, new Msg(Action.ToggleLayout)); break;
            case 'r':
                ui.ReducedMotion = !ui.ReducedMotion;
                Console.WriteLine($"[board] reduced motion {(ui.ReducedMotion ? "on" : "off")}");
                break;
        }
    }

    // Render ------------------------------------------------------------------------------------

    protected override void Render(Ui<Msg> ui)
    {
        if (gridCells > 0) { RenderGrid(ui); return; }

        float gap = _dense ? 6 : 12;
        ui.Root.Padding(24).Gap(16);

        using (ui.Row().Key(1).Height(44).Gap(10).Begin())
        {
            ToolButton(ui, 1, Palette[1], new Msg(Action.Add));
            ToolButton(ui, 2, Palette[0], new Msg(Action.Shuffle));
            ToolButton(ui, 3, Palette[3], new Msg(Action.ToggleLayout));
            ToolButton(ui, 4, Palette[2], new Msg(Action.ToggleDensity));
            ui.Spacer();
            // Item count as pips: shows insertion/removal without text.
            using (ui.Row().Key(5).Gap(4).AlignItems(Align.Center).Begin())
                for (int i = 0; i < _items.Count; i++)
                    ui.Box().Key(_items[i].Id).Size(8, 8).Radius(4).Fill(_items[i].Color).Animate(SpringSpec.Snappy);
        }

        using (ui.Box().Key(2).Grow().Gap(gap).Direction(_rowLayout ? Axis.Row : Axis.Column).Begin())
        {
            foreach (Item item in _items) RenderCard(ui, item);
        }
    }

    private static void ToolButton(Ui<Msg> ui, int key, ColorF color, Msg msg) =>
        ui.Box().Key(key).Size(44, 44).Radius(12).Fill(color)
            .HoverFill(Lighten(color, 0.25f)).PressedFill(Lighten(color, -0.25f)).OnClick(msg);

    private void RenderCard(Ui<Msg> ui, in Item item)
    {
        float height = item.Expanded ? 132 : (_dense ? 48 : 60);
        var card = ui.Row().Key(item.Id).Padding(12).Gap(12).AlignItems(Align.Center).Radius(14)
            .Fill(Card).HoverFill(CardHover).Border(item.Expanded ? 2 : 0, item.Color)
            .OnClick(new Msg(Action.Expand, item.Id))
            .Animate(new SpringSpec(0.42, 0.18));
        if (_rowLayout) card.Grow().Direction(Axis.Column).AlignItems(Align.Stretch);
        else card.Height(height);

        using (card.Begin())
        {
            ui.Box().Key(1).Size(36, 36).Radius(item.Expanded ? 18 : 9).Fill(item.Color);

            // A "content" area: bars standing in for text until text was drawn.
            using (ui.Column().Key(2).Grow().Gap(6).Justify(Justify.Center).Begin())
            {
                ui.Box().Key(1).Height(8).MaxWidth(item.Expanded ? 420 : 260).Radius(4).Fill(Track);
                ui.Box().Key(2).Height(8).MaxWidth(item.Expanded ? 300 : 160).Radius(4).Fill(Dim);
                if (item.Expanded)
                {
                    ui.Box().Key(3).Height(8).MaxWidth(360).Radius(4).Fill(Dim);
                    ui.Box().Key(4).Height(8).MaxWidth(220).Radius(4).Fill(Dim);
                }
            }

            // Switch: the knob's position comes from layout (Justify) and springs because the card animates.
            using (ui.Row().Key(3).Size(56, 30).Padding(3).Radius(15)
                .Fill(item.On ? item.Color : Track).Justify(item.On ? Justify.End : Justify.Start)
                .OnClick(new Msg(Action.Switch, item.Id)).Begin())
                ui.Box().Key(1).Size(24, 24).Radius(12).Fill(ColorF.White);

            ui.Box().Key(4).Size(22, 22).Radius(11).Fill(Dim)
                .HoverFill(Palette[4]).PressedFill(Lighten(Palette[4], -0.3f)).OnClick(new Msg(Action.Remove, item.Id));
        }
    }

    private void RenderGrid(Ui<Msg> ui)
    {
        const int PerRow = 25;
        ui.Root.Padding(_pulse ? 40 : 12).Gap(3);
        int rows = (gridCells + PerRow - 1) / PerRow;
        for (int r = 0; r < rows; r++)
        {
            using (ui.Row().Key(r).Grow().Gap(3).Animate(SpringSpec.Snappy).Begin())
            {
                for (int c = 0; c < PerRow; c++)
                {
                    int i = r * PerRow + c;
                    if (i >= gridCells) break;
                    bool on = _cells[i];
                    ui.Box().Key(c).Grow(on ? 4 : 1).Radius(on ? 10 : 3)
                        .Fill(on ? Palette[i % Palette.Length] : Dim).HoverFill(on ? Palette[i % Palette.Length] : Track)
                        .OnClick(new Msg(Action.Cell, i));
                }
            }
        }
    }

    private static ColorF Lighten(ColorF c, float amount) => amount >= 0
        ? new ColorF(c.R + (1 - c.R) * amount, c.G + (1 - c.G) * amount, c.B + (1 - c.B) * amount, c.A)
        : new ColorF(c.R * (1 + amount), c.G * (1 + amount), c.B * (1 + amount), c.A);

    // Bench: synthetic clicks through PostEvent, hit-tested against what is on screen ------------

    protected override double NextTick(UiContext ui) => Math.Min(_nextStep, _benchEnd);

    protected override void OnTick(UiContext ui)
    {
        if (LastUpdateMs > 0) _updateMs.Add(LastUpdateMs);
        if (ui.Now >= _benchEnd)
        {
            if (!_reported)
            {
                _reported = true;
                Console.WriteLine($"[bench] app update (render+reconcile+layout) ms: {_updateMs.Compute()} | nodes {Tree.NodeCount}");
                _benchEnd = ui.Now + 1.5; // let springs settle, then quit
                _nextStep = double.PositiveInfinity;
                return;
            }
            ui.Quit();
            return;
        }

        if (gridCells > 0 && _step % 6 == 5)
            Dispatch(ui, new Msg(Action.Pulse)); // layout change touching every cell
        RectF target = gridCells > 0 ? GridTarget() : BoardTarget();
        if (target.Width > 0)
        {
            var c = target.Center;
            ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.PointerMove, X = c.X, Y = c.Y });
            ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.PointerDown, Button = PointerButton.Left, X = c.X, Y = c.Y });
            ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.PointerUp, Button = PointerButton.Left, X = c.X, Y = c.Y });
        }
        _step++;
        _nextStep = ui.Now + 0.15;
    }

    private RectF BoardTarget()
    {
        const int Root = ElementTree<Msg>.RootVisualId;
        int toolbar = Tree.FindChild(Root, 1), list = Tree.FindChild(Root, 2);
        int card = _items.Count > 0 ? Tree.FindChild(list, _items[_step % _items.Count].Id) : -1;
        int id = (_step % 8) switch
        {
            0 => Tree.FindChild(toolbar, 2),          // shuffle
            1 => card,                                // expand
            2 => card > 0 ? Tree.FindChild(card, 3) : -1, // switch
            3 => _items.Count < 9 ? Tree.FindChild(toolbar, 1) : (card > 0 ? Tree.FindChild(card, 4) : -1), // add or remove
            4 => Tree.FindChild(toolbar, 4),          // density
            5 => card,                                // expand/collapse
            6 => Tree.FindChild(toolbar, 3),          // layout
            _ => _items.Count > 4 && card > 0 ? Tree.FindChild(card, 4) : Tree.FindChild(toolbar, 1),
        };
        return id > 0 ? Tree.LayoutRect(id) : default;
    }

    private RectF GridTarget()
    {
        int cell = _rng.Next(gridCells);
        int row = Tree.FindChild(ElementTree<Msg>.RootVisualId, cell / 25);
        return Tree.LayoutRect(Tree.FindChild(row, cell % 25));
    }
}
