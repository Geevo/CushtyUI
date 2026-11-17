// Inbox: text (HarfBuzz shaping, FreeType glyph atlas), wrapping, ellipsis, animated text colour,
// clipping, keyboard focus and a virtualised list scrolled on the render thread.
//
//   (no args)          a sidebar of controls plus a 100,000-row virtualised list
//   --rows <n>         list length (default 100000)
//   --eager            describe every row up front, for comparison
//   --empty            an empty window (working-set baseline)
//   --glyphs <n>       stress mode: about n glyphs of text on screen, colour animating continuously
//   --bench <seconds>  drive the real input path (wheel scrolling, or colour pulses in --glyphs mode),
//                      then print app-side counters and quit
//   --immediate        present without vsync (benchmarking)
//   --type             with --bench: click into the 1,000-character notes field, wait 0.5 s for its focus ring to
//                      settle, then type 30 characters/s instead of scrolling
//   --type-search      with --bench: scroll the list to its end, click into the search field, wait 0.5 s, then type
//                      "al", Backspace, Backspace, ... at 30 keys/s (the list shrinks and grows under a deep scroll offset)
//   --busy             with --type: flip the accent colour every 0.4 s, so something is always animating while keys arrive
//   --rich             the notes as a rich-text editor holding the same text (with --type: compare the two editors)
//   --spell on|off     type a phrase with typos in it, with the notes spellchecked (en_GB) or not (compare the two)
//   --drag             with --bench: hold the list's scrollbar thumb and sweep it end to end and back once a second
//                      (1000 Hz pointer moves, one per event batch); counts presented frames that showed a blank gap in the list
//   --resize <W>x<H>   with --bench: post a synthetic resize to W×H physical px at bench step 120 (2 s in scroll mode)
//                      (exercises one-time capacity growth when a bigger window draws more quads)
//
// Keys: Tab / Shift+Tab move focus, Enter / Space activate, Esc leaves a text field, then quits.
// Wheel or trackpad scrolls. The search field filters the list by sender.

using System.Text;
using GpuCs;
using GpuCs.Compositing;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

int rows = 100_000, glyphs = 0, resizeW = 0, resizeH = 0;
double bench = 0;
bool eager = false, empty = false, type = false, typeSearch = false, drag = false, busy = false, rich = false;
int spell = -1;
var pacing = GpuCs.Graphics.WebGpu.PresentPacing.Fifo;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--rows": rows = int.Parse(args[++i]); break;
        case "--glyphs": glyphs = int.Parse(args[++i]); break;
        case "--bench": bench = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
        case "--resize":
            string[] wh = args[++i].Split('x');
            resizeW = int.Parse(wh[0]);
            resizeH = int.Parse(wh[1]);
            break;
        case "--eager": eager = true; break;
        case "--empty": empty = true; break;
        case "--type": type = true; break;
        case "--type-search": type = typeSearch = true; break;
        case "--drag": drag = true; break;
        case "--busy": busy = true; break;
        case "--rich": rich = true; break;
        case "--spell": spell = args[++i] == "on" ? 1 : 0; break;
        case "--immediate": pacing = GpuCs.Graphics.WebGpu.PresentPacing.Immediate; break;
    }
}

return DesktopHost.Run(new InboxApp(rows, glyphs, bench, resizeW, resizeH) { Eager = eager, Empty = empty, TypeBench = type, TypeSearch = typeSearch, DragBench = drag, Busy = busy, Rich = rich, Spell = spell },
    new DesktopOptions { Title = "gpu-cs · Inbox", Width = glyphs > 0 ? 1400 : 1100, Height = glyphs > 0 ? 940 : 720, Pacing = pacing });

public enum Action : byte { None, Select, Count, Theme, Wrap }

public readonly record struct Msg(Action Action, int Id = 0);

public sealed class InboxApp(int rowCount, int glyphTarget, double benchSeconds, int resizeW = 0, int resizeH = 0) : UiApp<Msg>
{
    private static readonly ColorF Panel = ColorF.FromRgb(0x17181E);
    private static readonly ColorF RowA = ColorF.FromRgb(0x1C1D24);
    private static readonly ColorF RowB = ColorF.FromRgb(0x202129);
    private static readonly ColorF RowHover = ColorF.FromRgb(0x2A2C36);
    private static readonly ColorF Selected = ColorF.FromRgb(0x24365C);
    private static readonly ColorF Muted = ColorF.FromRgb(0x8A8D9A);
    private static readonly ColorF Accent = ColorF.FromRgb(0x4C8DFF);
    private static readonly ColorF Warm = ColorF.FromRgb(0xFFB020);
    private static readonly ColorF Button = ColorF.FromRgb(0x2A2C36);
    private static readonly ColorF ButtonHover = ColorF.FromRgb(0x353845);

    private const string Paragraph =
        "Text is shaped with HarfBuzz on the app thread and rasterised by FreeType into an R8 atlas on " +
        "the render thread. Labels re-layout only when their characters, style or width change; an " +
        "unchanged label costs one compare and allocates nothing.";

    private static readonly string[] Words = ["build", "release", "review", "notes", "layout", "glyph", "atlas", "spring", "scroll", "focus",
        "render", "thread", "commit", "frame", "budget", "shader", "cache", "metrics", "planning", "draft"];
    private static readonly string[] People = ["Ada", "Grace", "Linus", "Barbara", "Ken", "Margaret", "Dennis", "Frances", "Alan", "Radia"];

    public bool Eager { get; init; }
    public bool Empty { get; init; }
    public bool TypeBench { get; init; }
    public bool TypeSearch { get; init; }
    /// <summary>--busy with --type: flip the accent every 0.4 s, so colours are always springing while keys arrive.</summary>
    public bool Busy { get; init; }
    public bool DragBench { get; init; }
    // The notes as a rich-text editor holding the same text, to compare typing into the two.
    public bool Rich { get; init; }
    /// <summary>-1: no --spell; 0: typos typed, checking off; 1: typos typed and checked.</summary>
    public int Spell
    {
        get => _spell;
        init
        {
            _spell = value;
            if (value != 1) return;
            var checker = new GpuCs.Text.SpellChecker("en_GB");
            checker.Load();
            Spelling = checker;
        }
    }
    private readonly int _spell = -1;

    // Text fields: app state like any other. The list shows the rows whose sender starts with the search.
    private readonly TextEditor _search = new(32);
    private readonly TextEditor _notes = new(2048) { Multiline = true };
    private readonly RichTextState _richNotes = new(2048);
    private int[] _matches = [];
    private int _matchCount, _filteredVersion = -1;
    private const string Phrase = "the quick brown fox jumps over the lazy dog. ";
    private const string Typos = "teh quick brwon fox jumsp over the lazy dgo. "; // as long as Phrase

    private int _selected = -1;
    private int _count;
    private bool _warm;
    private bool _narrow;

    // Bench.
    private double _benchEnd = double.PositiveInfinity, _nextStep = double.PositiveInfinity;
    private int _step, _rendersAtStart;
    private long _appAllocAtStart, _appAllocAtHalf, _renderAllocAtHalf;
    private int _rendersAtHalf;
    private bool _reported;
    private readonly SampleWindow _updateMs = new();
    private long _maxUpdateAlloc;
    private long _tickAlloc;                       // typing: app-thread bytes at the previous keystroke
    private int _keystrokes, _allocatingKeystrokes;
    private long _keystrokeBytes;
    private RectF _dragTrack;                      // drag bench: the thumb's track, and its samples
    private int _dragSamples, _dragGapSamples, _dragSecondHalfSamples, _dragSecondHalfGaps;
    private float _dragWorstGap;
    private double _dragStart;
    private long _dragSampledFrame = -1;
    private int _dragMoves;

    protected override void Started(UiContext ui)
    {
        // Run the static constructor (palette fields) now: NativeAOT runs it lazily on first access, which
        // would otherwise show up as a one-time 40-byte allocation in the first themed render.
        _ = Warm;
        if (ui.Shaper == null) Console.Error.WriteLine("[inbox] no font found; text will be empty (set GPUCS_FONT).");
        _matches = new int[rowCount];
        var notes = new char[1000];
        for (int i = 0; i < notes.Length; i++) notes[i] = Paragraph[i % Paragraph.Length];
        _notes.SetText(notes);
        _notes.MoveTo(0);
        _richNotes.SetText(notes);
        _richNotes.MoveTo(0);
        if (benchSeconds > 0)
        {
            _benchEnd = ui.Now + 1.0 + benchSeconds;
            _nextStep = ui.Now + 1.0;
            Console.WriteLine(glyphTarget > 0
                ? $"[bench] colour pulse every 0.4 s over ~{glyphTarget} glyphs for {benchSeconds:F1}s"
                : DragBench ? $"[bench] dragging the scrollbar thumb end to end and back once a second over {rowCount} rows for {benchSeconds:F1}s"
                : TypeBench ? $"[bench] typing 30 characters/s into a {(TypeSearch ? _search.Length : Rich ? _richNotes.Length : _notes.Length)}-character field for {benchSeconds:F1}s"
                : $"[bench] synthetic wheel input at 60 Hz over {rowCount} rows ({(Eager ? "eager" : "virtualised")}) for {benchSeconds:F1}s");
        }
    }

    protected override void Update(UiContext ui, Msg msg)
    {
        switch (msg.Action)
        {
            case Action.Select: _selected = _selected == msg.Id ? -1 : msg.Id; break;
            case Action.Count: _count++; break;
            case Action.Theme: _warm = !_warm; break;
            case Action.Wrap: _narrow = !_narrow; break;
        }
    }

    protected override void OnKeyDown(UiContext ui, in PlatformEvent ev)
    {
        if (ev.Key == Keys.Escape) ui.Quit(); // a focused field takes Escape first (leaves the field)
    }

    // Render ------------------------------------------------------------------------------------

    // Row content is a pure function of the index, generated into a stack buffer on demand: 100,000
    // rows cost nothing until they scroll into view.
    private static uint Hash(int i)
    {
        uint h = (uint)i * 2654435761u + 0x9E3779B9u;
        h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12;
        return h;
    }

    private static string Sender(int i) => People[Hash(i) % (uint)People.Length];

    private static int Subject(int i, Span<char> dst)
    {
        uint h = Hash(i + 1_000_003);
        int words = 4 + (int)(h % 10), len = 0;
        for (int w = 0; w < words; w++)
        {
            h = h * 1664525u + 1013904223u;
            string word = Words[(h >> 8) % (uint)Words.Length];
            word.CopyTo(dst[len..]);
            if (w == 0) dst[len] = char.ToUpperInvariant(word[0]);
            len += word.Length;
            dst[len++] = ' ';
        }
        "— follow-up on item ".CopyTo(dst[len..]);
        len += 20;
        (i + 1).TryFormat(dst[len..], out int written);
        return len + written;
    }

    // Rows whose sender starts with the search text (case-insensitive); all rows when it's empty.
    private void Filter()
    {
        if (_filteredVersion == _search.TextVersion) return;
        _filteredVersion = _search.TextVersion;
        ReadOnlySpan<char> query = _search.Text.Trim();
        _matchCount = 0;
        for (int i = 0; i < rowCount; i++)
            if (query.IsEmpty || Sender(i).AsSpan().StartsWith(query, StringComparison.OrdinalIgnoreCase))
                _matches[_matchCount++] = i;
    }

    protected override void Render(Ui<Msg> ui)
    {
        if (Empty) return;
        if (glyphTarget > 0) { RenderGlyphStress(ui); return; }
        Filter();

        ui.Root.Direction(Axis.Row).Padding(16).Gap(16);
        ColorF accent = _warm ? Warm : Accent;

        using (ui.Column().Key(1).Width(320).Padding(16).Gap(12).Radius(14).Fill(Panel).Clip().Begin())
        {
            ui.Text("gpu-cs").Key(1).FontSize(26).Bold().TextColor(accent).Animate(SpringSpec.Smooth);
            ui.Text("Virtualised lists").Key(2).FontSize(13).TextColor(Muted);
            ui.Text(Paragraph).Key(3).Wrap().MaxWidth(_narrow ? 200 : 0).LineHeight(1.4f).Animate(SpringSpec.Smooth);

            ButtonRow(ui, 4, $"Clicked {_count} times", new Msg(Action.Count));
            ButtonRow(ui, 5, _warm ? "Accent: warm" : "Accent: cool", new Msg(Action.Theme));
            ButtonRow(ui, 6, _narrow ? "Wrap width: narrow" : "Wrap width: wide", new Msg(Action.Wrap));

            ui.Text("A long label that does not fit in its box is truncated with an ellipsis at the arranged width")
                .Key(7).Ellipsis().TextColor(Muted);
            (_selected < 0 ? ui.Text("No message selected") : ui.Text($"Selected #{_selected + 1} from {Sender(_selected)}"))
                .Key(8).Ellipsis().TextColor(accent).Animate(SpringSpec.Smooth);
            ui.TextField(_search, "Search senders…").Key(11);
            // A multi-line field grows with its text; its scroller keeps the caret in view.
            // The rich editor scrolls itself, so it takes the space instead.
            if (Rich) ui.RichTextEditor(_richNotes, new Msg(Action.None), placeholder: "Notes").Key(12).Grow().MinHeight(60).Scrollbars().Label("Notes").Spellcheck(_spell == 1);
            else
                using (ui.Column().Key(12).Grow().MinHeight(60).Scroll().Scrollbars().Radius(6).Begin())
                    ui.TextField(_notes, "Notes").Key(1).LineHeight(1.3f).Spellcheck(_spell == 1);
            ui.Text($"{_matchCount:N0} of {rowCount:N0} rows · scrolling runs on the render thread").Key(10).FontSize(12).TextColor(Muted).Wrap(); // wraps at the column's arranged width
        }

        Element<Msg> list = ui.Column().Key(2).Grow().Radius(14).Fill(Panel).Padding(6).Gap(2);
        list.Scrollbars();
        if (Eager) list.Scroll(); else list.Virtualize(_matchCount, 40);
        using (var rows = list.Begin())
        {
            int first = Eager ? 0 : rows.First, end = Eager ? _matchCount : rows.End;
            Span<char> subject = stackalloc char[192];
            for (int r = first; r < end; r++)
            {
                int i = _matches[r];
                bool selected = i == _selected;
                using (ui.Row().Key(r).Height(40).Padding(12, 0).Gap(12).AlignItems(Align.Center).Radius(8)
                    .Fill(selected ? Selected : (r & 1) == 0 ? RowA : RowB).HoverFill(selected ? Selected : RowHover)
                    .OnClick(new Msg(Action.Select, i)).Begin())
                {
                    ui.Text($"#{i + 1}").Key(1).Width(56).FontSize(12).TextColor(Muted).TextAlign(TextAlign.End);
                    ui.Text(Sender(i)).Key(2).Width(84).Bold().TextColor(selected ? accent : ColorF.White).Animate(SpringSpec.Smooth);
                    ui.Text(subject[..Subject(i, subject)]).Key(3).Grow().Ellipsis().TextColor(selected ? ColorF.White : ui.Theme.Text);
                }
            }
        }
    }

    private static void ButtonRow(Ui<Msg> ui, int key, ReadOnlySpan<char> label, Msg msg)
    {
        using (ui.Row().Key(key).Height(36).Padding(12, 0).AlignItems(Align.Center).Radius(8)
            .Fill(Button).HoverFill(ButtonHover).PressedFill(RowA).OnClick(msg).Begin())
            ui.Text(label).Key(1).Grow();
    }

    private static void ButtonRow(Ui<Msg> ui, int key, [System.Runtime.CompilerServices.InterpolatedStringHandlerArgument("ui")] ref UiTextHandler<Msg> label, Msg msg)
    {
        using (ui.Row().Key(key).Height(36).Padding(12, 0).AlignItems(Align.Center).Radius(8)
            .Fill(Button).HoverFill(ButtonHover).PressedFill(RowA).OnClick(msg).Begin())
            ui.Text(ref label).Key(1).Grow();
    }

    private void RenderGlyphStress(Ui<Msg> ui)
    {
        // ~31 visible glyphs per label, 6 per row.
        const int PerLabel = 31, Columns = 6;
        int labels = (glyphTarget + PerLabel - 1) / PerLabel;
        ui.Root.Padding(12).Gap(1);
        ColorF color = _warm ? Warm : ui.Theme.Text;
        for (int r = 0; r * Columns < labels; r++)
        {
            using (ui.Row().Key(r).Height(15).Gap(8).Begin())
            {
                for (int c = 0; c < Columns && r * Columns + c < labels; c++)
                {
                    int i = r * Columns + c;
                    ui.Text($"Lorem-ipsum-dolor-sit-amet-{i:D4}").Key(c).Grow().FontSize(12).TextColor(color).Animate(SpringSpec.Smooth);
                }
            }
        }
    }

    // Bench -------------------------------------------------------------------------------------

    protected override double NextTick(UiContext ui) => Math.Min(_nextStep, _benchEnd);

    protected override void OnTick(UiContext ui)
    {
        if (_step > 0 && glyphTarget > 0)
        {
            _updateMs.Add(Stats.LastUpdateMs);
            _maxUpdateAlloc = Math.Max(_maxUpdateAlloc, Stats.LastUpdateAllocatedBytes);
        }
        if (_step == 0)
        {
            _rendersAtStart = Stats.RenderCount;
            _appAllocAtStart = GC.GetAllocatedBytesForCurrentThread();
        }
        if (DragBench ? _rendersAtHalf == 0 && _step > 0 && ui.Now - _dragStart >= benchSeconds / 2 : _step == (int)(benchSeconds * (TypeBench ? 15 : 30))) // halfway (60 steps/s scrolling, 30 typing): warm-up is over
        {
            _appAllocAtHalf = GC.GetAllocatedBytesForCurrentThread();
            _renderAllocAtHalf = Stats.RenderAllocatedBytes;
            _rendersAtHalf = Stats.RenderCount;
        }
        if (ui.Now >= _benchEnd)
        {
            if (!_reported)
            {
                _reported = true;
                long appNow = GC.GetAllocatedBytesForCurrentThread(); // read before any report string is formatted
                long appAlloc = appNow - _appAllocAtStart;
                Console.WriteLine($"[bench] app renders during bench: {Stats.RenderCount - _rendersAtStart} ({Stats.WindowShifts} for list window shifts) | app-thread allocated {appAlloc} bytes | nodes {Tree.NodeCount} | hover refreshes after scroll {Stats.HoverRefreshes} ({Stats.HoverChangesFromScroll} moved the hover)");
                if (TypeBench)
                    Console.WriteLine($"[bench] field: {(TypeSearch ? _search.Length : Rich ? _richNotes.Length : _notes.Length)} characters, {_matchCount} rows match | second half: {_allocatingKeystrokes} of {_keystrokes} keystrokes allocated ({_keystrokeBytes} bytes)");
                if (DragBench)
                    Console.WriteLine($"[bench] drag: {_dragMoves} pointer moves | {_dragGapSamples} of {_dragSamples} presented frames showed a gap in the list (second half {_dragSecondHalfGaps} of {_dragSecondHalfSamples}); largest gap {_dragWorstGap:F0} px");
                if (glyphTarget == 0)
                    Console.WriteLine($"[bench] second half: {Stats.RenderCount - _rendersAtHalf} renders, app thread allocated {appNow - _appAllocAtHalf} bytes ({Stats.RenderAllocatedBytes - _renderAllocAtHalf} in renders)");
                if (_updateMs.Count > 0)
                    Console.WriteLine($"[bench] app update ms: {_updateMs.Compute()} | max bytes allocated by one update: {_maxUpdateAlloc}");
                _benchEnd = ui.Now + 1.0;
                _nextStep = double.PositiveInfinity;
                return;
            }
            ui.Quit();
            return;
        }

        if (_step == 120 && resizeW > 0)
            ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.Resized, Width = resizeW, Height = resizeH, Scale = 1 });
        if (glyphTarget > 0)
        {
            Dispatch(ui, new Msg(Action.Theme)); // every label's colour springs; all glyphs redraw each frame
            _nextStep = ui.Now + 0.4;
        }
        else if (DragBench)
            DragStep(ui);
        else if (TypeBench)
        {
            if (TypeSearch && _step == 0)
            {
                // Scroll the list to its end first (pointer over it, End), so each filter keystroke shrinks
                // or grows the list under a deep scroll offset.
                var c = Tree.LayoutRect(Tree.FindChild(ElementTree<Msg>.RootVisualId, 2)).Center;
                ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.PointerMove, X = c.X, Y = c.Y });
                ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.KeyDown, Key = Keys.End });
            }
            else if (TypeSearch && _step < 30) { }
            else if (_step == (TypeSearch ? 30 : 0))
            {
                // Click into the notes (or search) field, like a user would, then type at 30 characters/s.
                int target = Tree.FindChild(Tree.FindChild(ElementTree<Msg>.RootVisualId, 1), TypeSearch ? 11 : 12);
                var at = Tree.LayoutRect(target);
                float x = at.X + 40, y = at.Y + 12;
                ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.PointerDown, Button = PointerButton.Left, X = x, Y = y, Clicks = 1 });
                ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.PointerUp, Button = PointerButton.Left, X = x, Y = y, Clicks = 1 });
            }
            else if (_step <= (TypeSearch ? 30 : 0) + 15)
            {
                // Half a second for the field's focus ring to finish animating. Keys typed during it waited for
                // the animation's next vsync-paced frame (up to a refresh more), which was the whole p99 tail.
            }
            else
            {
                if (Busy && _step % 12 == 0) Dispatch(ui, new Msg(Action.Theme));
                // Allocation between keystrokes = handling the previous one (edit, render, layout, commands).
                long now = GC.GetAllocatedBytesForCurrentThread();
                if (_step > (int)(benchSeconds * 15) + 1)
                {
                    _keystrokes++;
                    if (now != _tickAlloc) { _allocatingKeystrokes++; _keystrokeBytes += now - _tickAlloc; }
                }
                if (TypeSearch)
                {
                    // "al", Backspace, Backspace, ...: 100,000 → ~20,000 (A…) → ~10,000 (Al…) rows and back.
                    int k = _step % 4;
                    if (k < 2)
                    {
                        var ev = new PlatformEvent { Kind = PlatformEventKind.TextInput };
                        ev.SetText(k == 0 ? "a" : "l");
                        ui.PostEvent(ev);
                    }
                    else ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.KeyDown, Key = Keys.Backspace });
                }
                else
                {
                    var ev = new PlatformEvent { Kind = PlatformEventKind.TextInput };
                    ev.SetText((_spell >= 0 ? Typos : Phrase).AsSpan((_step - 1) % Phrase.Length, 1));
                    ui.PostEvent(ev);
                }
                _updateMs.Add(Stats.LastUpdateMs); // the previous keystroke's render + reconcile + layout
                _maxUpdateAlloc = Math.Max(_maxUpdateAlloc, Stats.LastUpdateAllocatedBytes);
            }
            _nextStep = ui.Now + 1 / 30.0;
            _tickAlloc = GC.GetAllocatedBytesForCurrentThread();
        }
        else
        {
            // Trackpad-like stream: 60 Hz deltas, direction flips every 1.5 s. The app only forwards
            // each delta as one command; the render thread animates and redraws on its own.
            int list = Tree.FindChild(ElementTree<Msg>.RootVisualId, 2);
            var c = Tree.LayoutRect(list).Center;
            float dir = (int)(_step / 90) % 2 == 0 ? 1 : -1;
            ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.Wheel, X = c.X, Y = c.Y, DeltaY = dir * 60 });
            _nextStep = ui.Now + 1 / 60.0;
        }
        _step++;
    }

    // Drag bench: a 1000 Hz mouse. One move per millisecond, each its own event batch (as real motion
    // events arrive while the app is idle). Every newly presented frame is sampled once, through the
    // snapshot (what is on screen): a gap is a vertical run in the list's viewport where no row is hit
    // (the 2 px row gap is allowed).
    private void DragStep(UiContext ui)
    {
        int list = Tree.FindChild(ElementTree<Msg>.RootVisualId, 2);
        RectF rect = Tree.LayoutRect(list);
        if (_step == 0)
        {
            var extent = new System.Numerics.Vector2(rect.Width, _matchCount * 42 - 2 + 12);
            Scrollbars.Track(rect, extent, 6, 1, out _dragTrack);
            Scrollbars.Thumb(rect, extent, 6, 1, 0, out RectF thumb);
            float x0 = _dragTrack.X + 3, y0 = thumb.Y + 5;
            _dragStart = ui.Now;
            ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.PointerMove, X = x0, Y = y0 });
            ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.PointerDown, Button = PointerButton.Left, X = x0, Y = y0, Clicks = 1 });
        }
        else
        {
            if (ui.PresentedFrame != _dragSampledFrame)
            {
                _dragSampledFrame = ui.PresentedFrame;
                float run = 0, worst = 0, x = rect.X + 30;
                for (float y = rect.Y + 8; y < rect.Bottom - 8; y++)
                {
                    if (ui.HitTest(x, y) == list) { run++; worst = MathF.Max(worst, run); }
                    else run = 0;
                }
                bool gap = worst > 3;
                _dragSamples++;
                if (gap) _dragGapSamples++;
                _dragWorstGap = MathF.Max(_dragWorstGap, gap ? worst : 0);
                if (ui.Now - _dragStart > benchSeconds / 2) { _dragSecondHalfSamples++; if (gap) _dragSecondHalfGaps++; }
                _updateMs.Add(Stats.LastUpdateMs);
                _maxUpdateAlloc = Math.Max(_maxUpdateAlloc, Stats.LastUpdateAllocatedBytes);
            }
            double phase = ui.Now - _dragStart; // one sweep down and back per second
            float u = 0.5f - 0.5f * MathF.Cos((float)(phase * 2 * Math.PI));
            // Stamped like a real event, so input->present measures the oldest unpresented move.
            ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.PointerMove, X = _dragTrack.X + 3, Y = _dragTrack.Y + 5 + u * (_dragTrack.Height - 40), Timestamp = System.Diagnostics.Stopwatch.GetTimestamp() });
            _dragMoves++;
        }
        _nextStep = ui.Now + 0.001;
    }
}
