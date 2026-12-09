using System.Globalization;
using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// Rich text in steady state: link hover, a selection drag and a scrolling list of paragraphs allocate nothing.
/// </summary>
public class RichTextAllocationTests
{
    private static readonly ColorF Link = new(0.45f, 0.7f, 1f);
    private static readonly ColorF LinkHover = new(0.3f, 0.5f, 1f, 0.25f);

    private static void Paragraphs(Ui<Msg> ui)
    {
        ui.Root.Pad(8).Gap(8).AlignItems(Align.Start);
        using (ui.Column().Id(1).Gap(6).Selectable())
        {
            ui.Text("Alpha beta gamma").Id(10);
            using (ui.Paragraph().Id(11).Width(200).Wrap())
            {
                ui.Span("Read the ");
                ui.Span("release notes").Underline().TextColor(Link).HoverFill(LinkHover).Radius(3).OnClick(Msg.Toggle);
                ui.Span(" before you ");
                ui.Span("upgrade").Bold();
                ui.Span(", then restart.");
            }

            ui.Text("Last line").Id(12);
        }
    }

    private static long Measure(HeadlessHost host, System.Action act)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        act();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private static long Frames(HeadlessHost host, int count)
    {
        long worst = 0;
        for (int i = 0; i < count; i++)
        {
            host.Clock.Set(host.Now + 1.0 / 60);
            worst = Math.Max(worst, Measure(host, host.Pump));
        }

        return worst;
    }

    private static Vector2 PointAt(HeadlessHost host, SceneApp app, int visual, int offset)
    {
        host.Compositor.TryGetBounds(visual, host.Now, out RectF bounds);
        Text.TextLayout layout = app.Tree.GetTextLayout(visual)!;
        int line = layout.LineOf(offset);
        return new Vector2(
            bounds.X + layout.CaretX(offset, line),
            bounds.Y + layout.Lines[line].Top + layout.Lines[line].Height / 2);
    }

    [Test, NotInParallel] // allocation counters, in a no-GC region
    public async Task HoveringALinkAllocatesNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(Paragraphs);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 360, Height = 240, Fonts = fonts });
        host.Settle();
        int column = app.Tree.FindChild(ElementTree<Msg>.RootVisualId, 1), para = app.Tree.FindChild(column, 11);
        Vector2 on = PointAt(host, app, para, 12), off = new(340, 220);
        int link = app.Tree.ChildAt(para, 1);
        long worst = 0;
        int frames = host.FramesRendered;
        using NoGc noGc = NoGc.Region();
        for (int round = 0; round < 6; round++)
        {
            long onMove = Measure(host, () => host.PointerMove(on.X, on.Y));
            long onFrames = Frames(host, 30);
            if (round == 0)
            {
                await Assert.That(app.Tree.HoveredVisualId).IsEqualTo(link);
            }

            long offMove = Measure(host, () => host.PointerMove(off.X, off.Y));
            long offFrames = Frames(host, 30);
            if (round >= 2)
            {
                worst = Math.Max(worst, Math.Max(Math.Max(onMove, onFrames), Math.Max(offMove, offFrames)));
            }
        }

        await Assert.That(host.FramesRendered - frames).IsGreaterThan(60); // the hover fill springs in and out
        await Allocations.AssertNone(worst);
    }

    [Test, NotInParallel] // allocation counters, in a no-GC region
    public async Task DraggingASelectionAllocatesNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(Paragraphs);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 360, Height = 240, Fonts = fonts });
        host.Settle();
        int column = app.Tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        int first = app.Tree.FindChild(column, 10), last = app.Tree.FindChild(column, 12);
        Vector2 from = PointAt(host, app, first, 2), to = PointAt(host, app, last, 6);
        long worst = 0;
        int frames = host.FramesRendered;
        using NoGc noGc = NoGc.Region();
        for (int round = 0; round < 6; round++)
        {
            long bytes = Measure(host, () =>
            {
                host.PointerDown(from.X, from.Y);
                for (int i = 1; i <= 40; i++)
                {
                    // Down the lines and back up, sweeping across each so most moves change the selection.
                    float fraction = i <= 20 ? i / 20f : (40 - i) / 20f;
                    float x = from.X + 190 * (i % 5) / 5f;
                    host.Clock.Set(host.Now + 1.0 / 60);
                    host.Post(new PlatformEvent
                    {
                        Kind = PlatformEventKind.PointerMove,
                        X = x,
                        Y = from.Y + (to.Y - from.Y) * fraction,
                    });
                    host.Pump();
                }

                host.PointerUp(from.X, from.Y);
            });
            bytes = Math.Max(bytes, Frames(host, 10));
            if (round >= 2)
            {
                worst = Math.Max(worst, bytes);
            }
        }

        await Assert.That(host.FramesRendered - frames).IsGreaterThan(150); // the highlight is redrawn as it moves
        await Allocations.AssertNone(worst);
    }

    [Test]
    [NotInParallel] // allocation counters
    public async Task ScrollingAListOfRichParagraphsAllocatesNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            using (var list = ui.Column().Id(1).Grow().Virtualize(400, 64).Selectable())
            {
                VirtualWindow rows = list.RowsOnScreen;
                for (int i = rows.First; i < rows.End; i++)
                {
                    using (ui.Paragraph().Id(i).Height(64).Wrap().Pad(4))
                    {
                        ui.Span($"Message {i} from ");
                        ui.Span("Ada").Bold();
                        ui.Span(": the build is ");
                        ui.Span("green").TextColor(new ColorF(0.4f, 0.9f, 0.5f));
                        ui.Span(", see ");
                        ui.Span("the report").Underline().TextColor(Link).HoverFill(LinkHover).OnClick(Msg.Toggle);
                        ui.Span(" for details.");
                    }
                }
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 300, Fonts = fonts });
        host.Settle();
        // A selection in the first rows, which scroll out (and drop it) and back.
        host.Click(40, 20, clicks: 2);
        await Assert.That(app.Tree.HasTextSelection).IsTrue();
        long worst = 0;
        for (int i = 0; i < 480; i++)
        {
            long bytes = Measure(host, () =>
            {
                host.Wheel(150, 150, 0, (i / 120) % 2 == 0 ? 40 : -40);
                host.Clock.Set(host.Now + 1.0 / 60);
                host.Pump();
            });
            if (i >= 240)
            {
                worst = Math.Max(worst, bytes);
            }
        }

        await Allocations.AssertNone(worst);
    }
}
