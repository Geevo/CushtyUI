using GpuCs.Compositing;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

/// <summary>what porting the mail client needed of the layout and drawing.</summary>
public class MailPortTests
{
    // ---- Rows with headings (VirtualHeaders) ----------------------------------------------------------------------

    private const float Row = 40, Heading = 30, ListHeight = 400;

    private static int[] EveryTenth(int count)
    {
        var rows = new int[(count + 9) / 10];
        for (int i = 0; i < rows.Length; i++) rows[i] = i * 10;
        return rows;
    }

    private static void Describe(Ui<Msg> ui, int count, int[] headed)
    {
        ui.Reset(400, 600);
        using var rows = ui.Column().Key(1).Height(ListHeight).Virtualize(count, Row).VirtualHeaders(headed, headed.Length, Heading).Begin();
        for (int i = rows.First; i < rows.End; i++)
            ui.Text($"Row {i}").Key(i);
    }

    private static void Pass(ElementTree<Msg> tree, Ui<Msg> ui, int count, int[] headed, double t)
    {
        for (int pass = 0; pass < 2; pass++)
        {
            Describe(ui, count, headed);
            tree.Update(ui, t);
            if (!tree.VirtualWindowsStale) break;
        }
    }

    private static void Settle(Compositor c, ref double t)
    {
        var scene = new SceneT();
        for (int i = 0; i < 2000 && (c.Tick(t) || i < 2); i++)
        {
            c.BuildScene(scene, t);
            t += 1 / 240.0;
        }
        c.BuildScene(scene, t);
    }

    private static void ScrollTo(ElementTree<Msg> tree, RecordingSink sink, int list, float dy, ref double t)
    {
        tree.Wheel(list, 0, dy, t);
        Settle(sink.Compositor, ref t);
        var snapshot = new PresentationSnapshot();
        sink.Compositor.WriteSnapshot(snapshot, t);
        tree.SyncScrollOffsets(snapshot);
    }

    [Test]
    public async Task HeadedRowsGetTheirHeadingsRoomAndTheRestMoveDown()
    {
        var sink = new RecordingSink();
        sink.Compositor.Apply(CompositorCommand.Viewport(400, 600, 1, 0));
        var tree = new ElementTree<Msg>(sink) { Shaper = new FakeShaper() };
        var ui = new Ui<Msg>();
        tree.Attach(ui);
        int[] headed = EveryTenth(1000);
        Pass(tree, ui, 1000, headed, 0);
        int list = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        RectF l = tree.LayoutRect(list);

        RectF first = tree.LayoutRect(tree.FindChild(list, 0));
        await Assert.That(first).IsEqualTo(new RectF(l.X, l.Y, l.Width, Row + Heading)); // a heading's room above row 0
        RectF ninth = tree.LayoutRect(tree.FindChild(list, 9));
        await Assert.That(ninth.Y).IsEqualTo(l.Y + Heading + 9 * Row);
        await Assert.That(ninth.Height).IsEqualTo(Row);
        RectF tenth = tree.LayoutRect(tree.FindChild(list, 10));
        await Assert.That(tenth.Y).IsEqualTo(l.Y + Heading + 10 * Row); // its own heading is inside its slot
        await Assert.That(tenth.Height).IsEqualTo(Row + Heading);

        // Deep in the list, the window holds the rows at the offset, headings counted.
        double t = 0;
        float top = 500 * Row + 50 * Heading; // row 500's top: 50 headings above it
        ScrollTo(tree, sink, list, top, ref t);
        Pass(tree, ui, 1000, headed, t);
        VirtualWindow w = tree.RealisedRows(list);
        await Assert.That(w.First).IsLessThanOrEqualTo(500);
        await Assert.That(w.End).IsGreaterThan(510);
        await Assert.That(tree.LayoutRect(tree.FindChild(list, 500)).Y - l.Y).IsEqualTo(top); // content space
        await Assert.That((double)sink.Compositor.GetScrollOffset(list, t).Y).IsEqualTo(top).Within(0.5);

        // The end is reachable: the extent counts every heading.
        ScrollTo(tree, sink, list, 1_000_000, ref t);
        Pass(tree, ui, 1000, headed, t);
        await Assert.That(tree.RealisedRows(list).End).IsEqualTo(1000);
        await Assert.That((double)sink.Compositor.GetScrollOffset(list, t).Y).IsEqualTo(1000 * Row + 100 * Heading - ListHeight).Within(0.5);
    }

    [Test]
    public async Task ChangingTheHeadingsMovesTheRows()
    {
        var sink = new RecordingSink();
        sink.Compositor.Apply(CompositorCommand.Viewport(400, 600, 1, 0));
        var tree = new ElementTree<Msg>(sink) { Shaper = new FakeShaper() };
        var ui = new Ui<Msg>();
        tree.Attach(ui);
        int[] headed = [0, 5];
        Pass(tree, ui, 50, headed, 0);
        int list = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        float y6 = tree.LayoutRect(tree.FindChild(list, 6)).Y;
        headed[1] = 7; // the same array, changed in place: the list kept a copy, so it sees the change
        Pass(tree, ui, 50, headed, 0);
        await Assert.That(tree.LayoutRect(tree.FindChild(list, 6)).Y).IsEqualTo(y6 - Heading);
    }

    // ---- Flex: growth past a max size, ellipsised text --------------------------------------------------------------

    [Test]
    public async Task AGrowingChildStopsAtItsMaxAndTheOthersShareTheRest()
    {
        var tree = new ElementTree<Msg>(new CompositorSink());
        var ui = new Ui<Msg>();
        ui.Reset(400, 100);
        using (ui.Row().Key(1).FillWidth().Begin())
        {
            ui.Box().Key(1).Grow().Height(10);
            ui.Box().Key(2).Grow(1000).MaxWidth(100).Height(10);
            ui.Box().Key(3).Grow().Height(10);
        }
        tree.Update(ui, 0);
        int row = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        await Assert.That(tree.LayoutRect(tree.FindChild(row, 1)).Width).IsEqualTo(150);
        await Assert.That(tree.LayoutRect(tree.FindChild(row, 2))).IsEqualTo(new RectF(150, 0, 100, 10)); // centred
        await Assert.That(tree.LayoutRect(tree.FindChild(row, 3)).X).IsEqualTo(250);
    }

    [Test]
    public async Task EllipsisedTextShrinksToFitItsRow()
    {
        var tree = new ElementTree<Msg>(new CompositorSink()) { Shaper = new FakeShaper() };
        var ui = new Ui<Msg>();
        ui.Reset(200, 100);
        using (ui.Row().Key(1).Width(200).Begin())
        {
            ui.Text(new string('x', 100)).Key(1).Ellipsis(); // far wider than the row
            ui.Box().Key(2).Size(50, 10);
        }
        tree.Update(ui, 0);
        int row = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        await Assert.That(tree.LayoutRect(tree.FindChild(row, 1)).Width).IsEqualTo(150);
        await Assert.That(tree.LayoutRect(tree.FindChild(row, 2)).X).IsEqualTo(150); // the box stays in the row
    }

    // ---- Borders: per side, dashed, dotted ------------------------------------------------------------------------

    private static RgbaImage Draw(Action<Ui<Msg>> box)
    {
        var app = new SceneApp(ui =>
        {
            ui.Root.Padding(20).Fill(ColorF.White);
            box(ui);
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 160, Height = 100 });
        host.Settle();
        return host.Capture();
    }

    private static bool Dark(RgbaImage img, int x, int y) => img.Pixel(x, y)[0] < 64;

    [Test]
    public async Task ABorderOnOneSideDrawsOnlyThatSide()
    {
        // A 100x40 box at (20, 20), a 2 px line along its bottom and a 4 px one down its left.
        RgbaImage img = Draw(ui => ui.Box().Size(100, 40).Fill(ColorF.White).Border(new Edges(4, 0, 0, 2), ColorF.Black));
        await Assert.That(Dark(img, 70, 59)).IsTrue();   // bottom
        await Assert.That(Dark(img, 70, 58)).IsTrue();
        await Assert.That(Dark(img, 70, 57)).IsFalse();
        await Assert.That(Dark(img, 21, 40)).IsTrue();   // left, 4 px
        await Assert.That(Dark(img, 23, 40)).IsTrue();
        await Assert.That(Dark(img, 24, 40)).IsFalse();
        await Assert.That(img.Pixel(70, 20)[0]).IsEqualTo((byte)255); // no top, not even a hairline
        await Assert.That(img.Pixel(119, 40)[0]).IsEqualTo((byte)255); // no right
    }

    [Test]
    public async Task DashedAndDottedBordersBreakAlongEachSide()
    {
        // 2 px wide: dashes 6 px with 6 px gaps; dots 2 px with 2 px gaps, fitted to the 100 px side.
        RgbaImage dashed = Draw(ui => ui.Box().Size(100, 40).Fill(ColorF.White).Border(2, ColorF.Black).BorderLine(BorderLine.Dashed));
        RgbaImage dotted = Draw(ui => ui.Box().Size(100, 40).Fill(ColorF.White).Border(2, ColorF.Black).BorderLine(BorderLine.Dotted));
        RgbaImage solid = Draw(ui => ui.Box().Size(100, 40).Fill(ColorF.White).Border(2, ColorF.Black));
        await Assert.That(Runs(solid, 20)).IsEqualTo(1);
        int dashes = Runs(dashed, 20);
        await Assert.That(dashes).IsGreaterThanOrEqualTo(7);
        await Assert.That(dashes).IsLessThanOrEqualTo(9);
        int dots = Runs(dotted, 20);
        await Assert.That(dots).IsGreaterThanOrEqualTo(20);
        await Assert.That(dots).IsLessThanOrEqualTo(30);
        await Assert.That(Dark(dashed, 20, 20)).IsTrue();  // a dash at each corner
        await Assert.That(Dark(dashed, 119, 20)).IsTrue();
        await Assert.That(Inside(dashed)).IsEqualTo((byte)255);
    }

    private static byte Inside(RgbaImage img) => img.Pixel(70, 40)[0];

    // How many dark runs along row y of the box's top edge.
    private static int Runs(RgbaImage img, int y)
    {
        int runs = 0;
        bool inRun = false;
        for (int x = 20; x < 120; x++)
        {
            bool dark = img.Pixel(x, y)[0] < 128;
            if (dark && !inRun) runs++;
            inRun = dark;
        }
        return runs;
    }

    // ---- Placing one child: AlignSelf -----------------------------------------------------------------------------

    [Test]
    public async Task AChildPlacesItselfAcrossItsColumn()
    {
        var tree = new ElementTree<Msg>(new CompositorSink()) { Shaper = new FakeShaper() };
        var ui = new Ui<Msg>();
        ui.Reset(400, 200);
        using (ui.Column().Key(1).Width(200).Begin())
        {
            ui.Text("abcd").Key(1);                       // stretched, as the column's items are
            ui.Text("abcd").Key(2).AlignSelf(Align.End);  // its own width, at the end
            ui.Text("abcd").Key(3).AlignSelf(Align.Center);
            ui.Text(new string('x', 400)).Key(4).AlignSelf(Align.Start); // wider than the column: fits it
        }
        tree.Update(ui, 0);
        int col = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        RectF a = tree.LayoutRect(tree.FindChild(col, 1)), b = tree.LayoutRect(tree.FindChild(col, 2));
        RectF c = tree.LayoutRect(tree.FindChild(col, 3)), d = tree.LayoutRect(tree.FindChild(col, 4));
        await Assert.That(a.Width).IsEqualTo(200);
        await Assert.That(b.Width).IsLessThan(200);
        await Assert.That(b.X + b.Width).IsEqualTo(200);
        await Assert.That(c.X).IsEqualTo((200 - c.Width) / 2);
        await Assert.That(d.X).IsEqualTo(0);
        await Assert.That(d.Width).IsEqualTo(200);
    }

    // ---- Flex basis and min sizes ----------------------------------------------------------------------------------

    [Test]
    public async Task AFixedSizeThatGrowsIsWhereItsGrowthStarts()
    {
        var tree = new ElementTree<Msg>(new CompositorSink());
        var ui = new Ui<Msg>();
        ui.Reset(400, 100);
        using (ui.Row().Key(1).Width(300).Begin())
        {
            ui.Box().Key(1).Width(50).Grow().Height(10);
            ui.Box().Key(2).Width(150).Grow().Height(10);
        }
        using (ui.Row().Key(2).Width(300).Begin())
        {
            ui.Box().Key(1).Width(0).Grow().MinWidth(200).Height(10); // its min doesn't count until the sharing
            ui.Box().Key(2).Width(0).Grow().Height(10);
        }
        tree.Update(ui, 0);
        int r1 = tree.FindChild(ElementTree<Msg>.RootVisualId, 1), r2 = tree.FindChild(ElementTree<Msg>.RootVisualId, 2);
        await Assert.That(tree.LayoutRect(tree.FindChild(r1, 1)).Width).IsEqualTo(100);
        await Assert.That(tree.LayoutRect(tree.FindChild(r1, 2)).Width).IsEqualTo(200);
        await Assert.That(tree.LayoutRect(tree.FindChild(r2, 1)).Width).IsEqualTo(200);
        await Assert.That(tree.LayoutRect(tree.FindChild(r2, 2))).IsEqualTo(new RectF(200, 10, 100, 10));
    }

    // ---- An icon's height follows its width ------------------------------------------------------------------------

    private static readonly VectorPath Wide = VectorPath.Parse("M0 0H40V20H0Z", new RectF(0, 0, 40, 20));

    private static void Banner(Ui<Msg> ui, float width)
    {
        ui.Reset(400, 400);
        using (ui.Column().Key(1).Width(width).Begin())
        {
            ui.Icon(Wide).Key(1).FillWidth().Role(Role.Decoration);
            ui.Box().Key(2).Size(10, 10);
        }
    }

    [Test]
    public async Task AnIconFillingItsColumnKeepsItsShape()
    {
        var tree = new ElementTree<Msg>(new CompositorSink());
        var ui = new Ui<Msg>();
        Banner(ui, 300);
        tree.Update(ui, 0);
        int col = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        await Assert.That(tree.LayoutRect(tree.FindChild(col, 1))).IsEqualTo(new RectF(0, 0, 300, 150));
        await Assert.That(tree.LayoutRect(tree.FindChild(col, 2)).Y).IsEqualTo(150); // what follows it moves too
        Banner(ui, 200);
        tree.Update(ui, 0);
        await Assert.That(tree.LayoutRect(tree.FindChild(col, 1))).IsEqualTo(new RectF(0, 0, 200, 100));
        await Assert.That(tree.LayoutRect(tree.FindChild(col, 2)).Y).IsEqualTo(100);
    }

    // ---- OnResize ------------------------------------------------------------------------------------------------

    private static int Taken(ElementTree<Msg> tree, Msg wanted)
    {
        int n = 0;
        while (tree.TryTakeMessage(out Msg m)) if (m == wanted) n++;
        return n;
    }

    [Test]
    public async Task OnResizeSaysWhenTheLaidOutSizeChangesAndOnlyThen()
    {
        var tree = new ElementTree<Msg>(new CompositorSink());
        var ui = new Ui<Msg>();
        void Describe(float w)
        {
            ui.Reset(w, 100);
            ui.Box().Key(1).FillWidth().Height(20).OnResize(Msg.Toggle);
        }
        Describe(400);
        tree.Update(ui, 0);
        await Assert.That(Taken(tree, Msg.Toggle)).IsEqualTo(1); // its first size
        Describe(400);
        tree.Update(ui, 0);
        await Assert.That(Taken(tree, Msg.Toggle)).IsEqualTo(0);
        Describe(300);
        tree.Update(ui, 0);
        await Assert.That(Taken(tree, Msg.Toggle)).IsEqualTo(1);
    }

    // ---- Keys past an int -------------------------------------------------------------------------------------------

    [Test]
    public async Task LongKeysKeepTheirIdentityPastAnInt()
    {
        var tree = new ElementTree<Msg>(new CompositorSink());
        var ui = new Ui<Msg>();
        long a = 1L << 40, b = 2L << 40; // the same low 32 bits
        void Describe(bool swapped)
        {
            ui.Reset(400, 100);
            using (ui.Column().Key(1).Begin())
            {
                ui.Box().Key(swapped ? b : a).Size(10, 10);
                ui.Box().Key(swapped ? a : b).Size(20, 20);
                ui.Box().Key(0).Size(30, 30); // an int key 0 is not the long key 0 << 40
            }
        }
        Describe(false);
        tree.Update(ui, 0);
        int col = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        int first = tree.ChildAt(col, 0), second = tree.ChildAt(col, 1);
        await Assert.That(first).IsNotEqualTo(second);
        await Assert.That(tree.ChildAt(col, 2)).IsEqualTo(tree.FindChild(col, 0));
        Describe(true);
        tree.Update(ui, 0);
        await Assert.That(tree.ChildAt(col, 0)).IsEqualTo(second); // moved, not re-made
        await Assert.That(tree.ChildAt(col, 1)).IsEqualTo(first);
    }

    // ---- Select all in static text by key ----------------------------------------------------------------------------

    [Test]
    public async Task SelectAllKeyedSelectsTheWholeSelectableText()
    {
        var tree = new ElementTree<Msg>(new CompositorSink()) { Shaper = new FakeShaper() };
        var ui = new Ui<Msg>();
        ui.Reset(400, 200);
        ui.Text("Above").Key(9);
        using (ui.Column().Key("body").Selectable().Begin())
        {
            ui.Text("First line").Key(1);
            using (ui.Box().Key(2).Begin())
                ui.Text("Second line").Key(1);
        }
        tree.Update(ui, 0);
        var buffer = new char[16];
        await Assert.That(tree.SelectAllKeyed("nothing")).IsFalse();
        await Assert.That(tree.SelectAllKeyed("body")).IsTrue();
        int length = tree.GetSelectedText(ref buffer); // it may grow the buffer
        string text = new(buffer, 0, length);
        await Assert.That(text).Contains("First line");
        await Assert.That(text).Contains("Second line");
        await Assert.That(text).DoesNotContain("Above");
    }

    // ---- OnChange and opening URLs ------------------------------------------------------------------------------------

    private sealed class ChangeApp(TextEditor editor) : UiApp<Msg>
    {
        public int Changes, Clicks;
        public void Rerender() => Invalidate();
        protected override void Render(Ui<Msg> ui)
        {
            ui.Root.Padding(10).Gap(10);
            ui.TextField(editor).Width(200).Label("Name").OnChange(Msg.Toggle);
            ui.Button(Msg.Inner, "Open");
        }

        protected override void Update(UiContext ui, Msg message)
        {
            if (message == Msg.Toggle) Changes++;
            if (message == Msg.Inner && ui.OpenUrl("https://example.com/a?b=c")) Clicks++;
        }
    }

    [Test]
    public async Task OnChangeComesWithTheUsersEditsNotTheAppsAndUrlsOpenThroughTheHost()
    {
        var editor = new TextEditor();
        var app = new ChangeApp(editor);
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 120, Fonts = fonts });
        host.Settle();
        host.Click("Name", Role.TextField);
        host.Type("ab");
        host.Key(Keys.Backspace);
        host.Settle();
        int typed = app.Changes;
        await Assert.That(editor.Value).IsEqualTo("a");
        await Assert.That(typed).IsGreaterThanOrEqualTo(2);
        host.Key(Keys.Left); // the caret moving is not a change
        editor.SetText("set by the app");
        app.Rerender();
        host.Settle();
        await Assert.That(app.Changes).IsEqualTo(typed);

        host.Click("Open", Role.Button);
        host.Settle();
        await Assert.That(app.Clicks).IsEqualTo(1);
        await Assert.That(host.OpenedUrls.Count).IsEqualTo(1);
        await Assert.That(host.OpenedUrls[0]).IsEqualTo("https://example.com/a?b=c");
    }

    // ---- Rounded clipping ------------------------------------------------------------------------------------------

    [Test]
    public async Task AClipFollowsItsRoundedCorners()
    {
        // A black child fills a 100x60 box at (20, 20) that clips with a 20 px radius.
        RgbaImage img = Draw(ui =>
        {
            using (ui.Box().Size(100, 60).Radius(20).Clip().Begin())
                ui.Box().Size(100, 60).Fill(ColorF.Black);
        });
        await Assert.That(img.Pixel(20, 20)[0]).IsEqualTo((byte)255); // the corner is cut away
        await Assert.That(img.Pixel(22, 22)[0]).IsGreaterThan((byte)200);
        await Assert.That(img.Pixel(119, 79)[0]).IsEqualTo((byte)255);
        await Assert.That(Dark(img, 70, 21)).IsTrue();  // the straight edges are not
        await Assert.That(Dark(img, 21, 50)).IsTrue();
        await Assert.That(Dark(img, 70, 50)).IsTrue();
        // The arc is antialiased: pixels along it are part-covered.
        int partial = 0;
        for (int y = 20; y < 40; y++)
            for (int x = 20; x < 40; x++)
                if (img.Pixel(x, y)[0] is > 30 and < 225) partial++;
        await Assert.That(partial).IsGreaterThanOrEqualTo(10);
    }

    // ---- The rich editor's quote, rule and code colours -------------------------------------------------------------

    private static int Near(RgbaImage img, byte r, byte g, byte b)
    {
        int n = 0;
        for (int y = 0; y < img.Height; y++)
            for (int x = 0; x < img.Width; x++)
            {
                ReadOnlySpan<byte> p = img.Pixel(x, y);
                if (Math.Abs(p[0] - r) < 12 && Math.Abs(p[1] - g) < 12 && Math.Abs(p[2] - b) < 12) n++;
            }
        return n;
    }

    [Test]
    public async Task ARichEditorOnItsOwnPageTakesItsQuoteRuleAndCodeColours()
    {
        var state = RichTextState.FromHtml("<blockquote>Quoted words here</blockquote><pre>code block</pre>");
        var style = new RichTextStyle
        {
            Color = ColorF.Black,
            QuoteColor = new ColorF(0.8f, 0, 0),    // red text
            RuleColor = new ColorF(0, 0.8f, 0),     // a green bar
            CodeFill = new ColorF(0, 0, 0.8f),      // on blue
        };
        var app = new SceneApp(ui =>
        {
            ui.Root.Padding(10).Fill(ColorF.White);
            ui.RichTextEditor(state, Msg.None, style).Width(300).Height(140).Fill(ColorF.White);
        });
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 320, Height = 160, Fonts = fonts });
        host.Settle();
        RgbaImage img = host.Capture();
        await Assert.That(Near(img, 0, 204, 0)).IsGreaterThan(20);   // the bar
        await Assert.That(Near(img, 204, 0, 0)).IsGreaterThan(5);    // the quote's text
        await Assert.That(Near(img, 0, 0, 204)).IsGreaterThan(200);  // the code block's fill
    }

    // ---- SVG without a viewBox ---------------------------------------------------------------------------------------

    private static string? WithViewBox(string svg) => SvgViewBox.Add(System.Text.Encoding.UTF8.GetBytes(svg)) is { } b ? System.Text.Encoding.UTF8.GetString(b) : null;

    [Test]
    public async Task AnSvgThatStatesItsSizeGetsTheViewBoxItImplies()
    {
        await Assert.That(WithViewBox("<?xml version=\"1.0\"?><svg xmlns=\"http://www.w3.org/2000/svg\" width=\"40\" height=\"20px\"><rect width=\"100%\" height=\"100%\"/></svg>"))
            .IsEqualTo("<?xml version=\"1.0\"?><svg viewBox=\"0 0 40 20\" xmlns=\"http://www.w3.org/2000/svg\" width=\"40\" height=\"20px\"><rect width=\"100%\" height=\"100%\"/></svg>");
        await Assert.That(WithViewBox("<svg width=\"40\" height=\"20\" viewBox=\"0 0 4 2\"></svg>")).IsNull();
        await Assert.That(WithViewBox("<svg width=\"50%\" height=\"20\"></svg>")).IsNull();
        await Assert.That(WithViewBox("<svg></svg>")).IsNull();
        await Assert.That(WithViewBox("\u0089PNG")).IsNull();
    }

    // ---- Colours ---------------------------------------------------------------------------------------------------

    [Test]
    public async Task HexMixAndOklab()
    {
        ColorF orange = ColorF.Hex("#ff8000");
        await Assert.That(orange.R).IsEqualTo(1f);
        await Assert.That((double)orange.G).IsEqualTo(128 / 255.0).Within(1e-4);
        await Assert.That(orange.A).IsEqualTo(1f);
        await Assert.That((double)ColorF.Hex("00ff0088").A).IsEqualTo(136 / 255.0).Within(1e-4);
        await Assert.That(ColorF.TryParseHex("#zzz", out _)).IsFalse();
        ColorF grey = ColorF.Black.Mix(ColorF.White, 0.25f);
        await Assert.That(grey.R).IsEqualTo(0.25f);
        await Assert.That(orange.WithAlpha(0.5f).A).IsEqualTo(0.5f);
        (float l, float a, float b, float alpha) = orange.ToOklab();
        ColorF back = ColorF.FromOklab(l, a, b, alpha);
        await Assert.That((double)back.R).IsEqualTo(orange.R).Within(1e-3);
        await Assert.That((double)back.G).IsEqualTo(orange.G).Within(1e-3);
        await Assert.That((double)back.B).IsEqualTo(orange.B).Within(1e-3);
        await Assert.That((double)ColorF.White.ToOklab().L).IsEqualTo(1.0).Within(1e-3);
    }
}
