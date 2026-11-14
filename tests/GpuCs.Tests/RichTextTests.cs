using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Desktop;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>Paragraphs of styled spans: one layout, glyphs and pieces handed to each span's visual.</summary>
public class RichTextTests
{
    private sealed class Rig : IDisposable
    {
        public readonly FontLibrary Fonts = Headless.BundledFonts();
        public readonly HarfBuzzShaper Shaper;
        public readonly RecordingSink Sink = new();
        public readonly ElementTree<Msg> Tree;
        public readonly Ui<Msg> Ui = new();
        public readonly PresentationSnapshot Snapshot = new();

        public Rig()
        {
            Shaper = Fonts.CreateShaper();
            Sink.Compositor.Apply(CompositorCommand.Viewport(400, 300, 1, 0));
            Tree = new ElementTree<Msg>(Sink) { Shaper = Shaper };
        }

        public void Update(Action<Ui<Msg>> render, double t = 0)
        {
            Ui.Reset(400, 300);
            Ui.Root.AlignItems(Align.Start);
            render(Ui);
            Tree.Update(Ui, t, animate: false);
            Sink.Compositor.Tick(t);
            Sink.Compositor.WriteSnapshot(Snapshot, t);
        }

        public void Dispose()
        {
            Shaper.Dispose();
            Fonts.Dispose();
        }
    }

    private const string Lorem = "Plain text then a link that runs on for long enough to wrap onto the next line and then more plain text.";

    private static void Mixed(Ui<Msg> ui)
    {
        using (ui.Paragraph().Key(1).Width(360).FontSize(14).Wrap().Begin())
        {
            ui.Span("Small ");
            ui.Span("Large bold ").FontSize(28).Bold();
            ui.Span("italic ").Italic();
            ui.Span("struck").Strikethrough().FontSize(10);
        }
    }

    [Test]
    public async Task EachSpanGetsTheGlyphsOfItsCharactersInItsOwnFontAndSize()
    {
        using var rig = new Rig();
        rig.Update(Mixed);
        int p = rig.Tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        TextLayout layout = rig.Tree.GetTextLayout(p)!;
        await Assert.That(layout.Runs.Length).IsEqualTo(4);
        int total = 0;
        (int Font, float Size)[] want = [(0, 14), (1, 28), (2, 14), (0, 10)];
        for (int k = 0; k < 4; k++)
        {
            var run = rig.Sink.Compositor.GetTextRun(rig.Tree.ChildAt(p, k));
            await Assert.That(run.Font).IsEqualTo(want[k].Font);
            await Assert.That(run.Size).IsEqualTo(want[k].Size);
            await Assert.That(run.Count).IsGreaterThan(0);
            total += run.Count;
        }
        await Assert.That(total).IsEqualTo(layout.GlyphCount);
        await Assert.That(rig.Sink.Compositor.GetTextRun(p).Count).IsEqualTo(0); // no ellipsis: nothing left on the paragraph
    }

    [Test]
    public async Task BaselinesLineUpAcrossSizesAndTheLineFitsTheTallestRun()
    {
        using var rig = new Rig();
        rig.Update(Mixed);
        int p = rig.Tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        TextLayout layout = rig.Tree.GetTextLayout(p)!;
        await Assert.That(layout.LineCount).IsEqualTo(1);
        float min = float.MaxValue, max = float.MinValue;
        foreach (LayoutGlyph g in layout.Glyphs) { min = MathF.Min(min, g.Y); max = MathF.Max(max, g.Y); }
        await Assert.That(max - min).IsLessThanOrEqualTo(0.5f);
        FontMetrics big = rig.Shaper.GetMetrics(FontId.Bold, 28), small = rig.Shaper.GetMetrics(FontId.Regular, 14);
        await Assert.That(layout.Lines[0].Baseline - layout.Lines[0].Top).IsGreaterThanOrEqualTo(big.Ascent - 0.5f);
        await Assert.That(layout.Height).IsGreaterThan(small.LineHeight);
    }

    [Test]
    public async Task AStrikethroughIsAPieceAcrossItsGlyphsAboveTheBaseline()
    {
        using var rig = new Rig();
        rig.Update(Mixed);
        int p = rig.Tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        int struck = rig.Tree.ChildAt(p, 3);
        var rects = new Vector4[4];
        await Assert.That(rig.Sink.Compositor.GetTextRects(struck, CommandKind.BoxRect, rects)).IsEqualTo(1);
        Vector4 box = rects[0];
        await Assert.That(rig.Sink.Compositor.GetTextRects(struck, CommandKind.LineRect, rects)).IsEqualTo(1);
        Vector4 line = rects[0];
        TextLayout layout = rig.Tree.GetTextLayout(p)!;
        float baseline = layout.Lines[0].Baseline + layout.PlaceOffsetY(rig.Tree.LayoutRect(p).Height);
        await Assert.That(line.X).IsEqualTo(box.X);
        await Assert.That(line.Z).IsEqualTo(box.Z);
        await Assert.That(line.Y + line.W).IsLessThan(baseline);
        await Assert.That(line.Y).IsGreaterThan(baseline - 10);
        // Plain spans draw no lines.
        await Assert.That(rig.Sink.Compositor.GetTextRects(rig.Tree.ChildAt(p, 0), CommandKind.LineRect, rects)).IsEqualTo(0);
    }

    private static void Linked(Ui<Msg> ui)
    {
        using (ui.Paragraph().Key(1).Width(200).FontSize(14).Wrap().Begin())
        {
            ui.Span("Plain text then ");
            ui.Span("a link that runs on long enough to wrap").Underline().OnClick(Msg.Toggle).HoverFill(new ColorF(0, 0, 1, 0.2f));
            ui.Span(" and more plain text after it.");
        }
    }

    [Test]
    public async Task AWrappedLinkIsHitOnlyInItsPiecesOfEachLine()
    {
        using var rig = new Rig();
        rig.Update(Linked);
        int p = rig.Tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        int link = rig.Tree.ChildAt(p, 1);
        TextLayout layout = rig.Tree.GetTextLayout(p)!;
        await Assert.That(layout.LineCount).IsGreaterThanOrEqualTo(2);
        var pieces = new Vector4[8];
        int count = rig.Sink.Compositor.GetTextRects(link, CommandKind.BoxRect, pieces);
        await Assert.That(count).IsGreaterThanOrEqualTo(2);
        await Assert.That(rig.Sink.Compositor.GetTextRects(link, CommandKind.LineRect, new Vector4[8])).IsEqualTo(count);
        RectF r = rig.Tree.LayoutRect(p);
        for (int i = 0; i < count; i++)
        {
            Vector4 q = pieces[i];
            await Assert.That(rig.Snapshot.HitTest(r.X + q.X + q.Z * 0.5f, r.Y + q.Y + q.W * 0.5f)).IsEqualTo(link);
        }
        // Left of the first piece, on its line, is the plain span before it.
        Vector4 first = pieces[0];
        await Assert.That(first.X).IsGreaterThan(10f);
        await Assert.That(rig.Snapshot.HitTest(r.X + 2, r.Y + first.Y + first.W * 0.5f)).IsNotEqualTo(link);

        // Pressed and released over a piece: its message.
        float x = r.X + first.X + 2, y = r.Y + first.Y + 2;
        int hit = rig.Snapshot.HitTest(x, y);
        rig.Tree.PointerMove(hit, 0.1);
        rig.Tree.PointerDown(hit, 0.1);
        await Assert.That(rig.Tree.PointerUp(hit, 0.2, out Msg message)).IsTrue();
        await Assert.That(message).IsEqualTo(Msg.Toggle);
    }

    [Test]
    public async Task ChangingASpansStyleReshapesOnlyThatParagraphAndAnUnchangedOneSendsNothing()
    {
        using var rig = new Rig();
        rig.Update(Linked);
        rig.Sink.Reset();
        rig.Update(Linked, 0.1);
        await Assert.That(rig.Sink.Glyphs).IsEqualTo(0);
        await Assert.That(rig.Sink.Count(CommandKind.SetRects)).IsEqualTo(0);

        rig.Update(ui =>
        {
            using (ui.Paragraph().Key(1).Width(200).FontSize(14).Wrap().Begin())
            {
                ui.Span("Plain text then ");
                ui.Span("a link that runs on long enough to wrap").Underline().Bold().OnClick(Msg.Toggle);
                ui.Span(" and more plain text after it.");
            }
        }, 0.2);
        int p = rig.Tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        await Assert.That(rig.Sink.Compositor.GetTextRun(rig.Tree.ChildAt(p, 1)).Font).IsEqualTo(FontId.Bold.Value);
        await Assert.That(rig.Sink.Glyphs).IsGreaterThan(0);
    }

    [Test]
    public async Task RightToLeftInsideLeftToRightSplitsASpanIntoPiecesInDisplayOrder()
    {
        using var rig = new Rig();
        rig.Update(ui =>
        {
            using (ui.Paragraph().Key(1).FontSize(14).Begin())
            {
                ui.Span("abc שלום ");
                ui.Span("עולם def").Underline();
            }
        });
        int p = rig.Tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        int second = rig.Tree.ChildAt(p, 1);
        var pieces = new Vector4[4];
        // "עולם" sits left of "שלום" (one right-to-left run), "def" at the right end: two pieces.
        await Assert.That(rig.Sink.Compositor.GetTextRects(second, CommandKind.BoxRect, pieces)).IsEqualTo(2);
        await Assert.That(pieces[0].X + pieces[0].Z).IsLessThan(pieces[1].X);
    }
}

/// <summary>Inline links: Tab, Enter, the focus ring on their pieces, and the semantic tree and AT-SPI.</summary>
public class LinkTests
{
    internal static void Render(Ui<Msg> ui)
    {
        ui.Root.Padding(8).Gap(8).AlignItems(Align.Start);
        ui.Text("Before").Key(1).OnClick(Msg.None);
        using (ui.Paragraph().Key(2).Width(150).Wrap().Begin())
        {
            ui.Span("Read the ");
            ui.Span("release notes").Underline().OnClick(Msg.Toggle);
            ui.Span(" or ");
            ui.Span("the guide").Underline().OnClick(Msg.Remove);
            ui.Span(" before you upgrade.");
        }
    }

    private static void Key(HeadlessHost host, int key)
    {
        host.Post(new Platform.PlatformEvent { Kind = Platform.PlatformEventKind.KeyDown, Key = key });
        host.Pump();
    }

    [Test]
    public async Task TabReachesEachLinkAndEnterActivatesIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var got = new List<Msg>();
        var app = new SceneApp(Render, got.Add);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 320, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        int p = app.Tree.FindChild(ElementTree<Msg>.RootVisualId, 2);
        int notes = app.Tree.ChildAt(p, 1), guide = app.Tree.ChildAt(p, 3);
        Key(host, Platform.Keys.Tab);
        await Assert.That(app.Tree.FocusedVisualId).IsEqualTo(app.Tree.FindChild(ElementTree<Msg>.RootVisualId, 1));
        Key(host, Platform.Keys.Tab);
        await Assert.That(app.Tree.FocusedVisualId).IsEqualTo(notes);
        host.Settle();
        // The focus ring is drawn around the link's pieces: its border, not the paragraph's.
        await Assert.That(host.Compositor.GetTextRects(notes, CommandKind.BoxRect, new Vector4[4])).IsGreaterThanOrEqualTo(1);
        Key(host, Platform.Keys.Tab);
        await Assert.That(app.Tree.FocusedVisualId).IsEqualTo(guide);
        Key(host, Platform.Keys.Enter);
        await Assert.That(got).Contains(Msg.Remove);
    }

    [Test]
    public async Task LinksAreChildrenOfTheirParagraphWithTheirOffsets()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(Render);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 320, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        IReadOnlyList<SemanticNode> nodes = app.Tree.GetSemantics();
        SemanticNode para = nodes.First(n => n.Name.StartsWith("Read the", StringComparison.Ordinal));
        await Assert.That(para.Role).IsEqualTo(Role.Text);
        await Assert.That(para.Name).IsEqualTo("Read the release notes or the guide before you upgrade.");
        int pi = nodes.ToList().IndexOf(para);
        SemanticNode[] links = nodes.Where(n => n.Parent == pi).ToArray();
        await Assert.That(links.Length).IsEqualTo(2);
        foreach (SemanticNode link in links)
        {
            await Assert.That(link.Role).IsEqualTo(Role.Link);
            await Assert.That(para.Name[link.LinkStart..link.LinkEnd]).IsEqualTo(link.Name);
            await Assert.That(link.Is(SemanticState.Focusable)).IsTrue();
        }
        await Assert.That(links[0].Name).IsEqualTo("release notes");
    }

    [Test, NotInParallel("atspi")]
    public async Task AScreenReaderFindsTheLinksThroughHypertext()
    {
        if (!OperatingSystem.IsLinux()) Skip.Test("AT-SPI is Linux only");
        using FontLibrary fonts = Headless.BundledFonts();
        var got = new List<Msg>();
        using var host = new HeadlessHost(new SceneApp(Render, got.Add),
            new HeadlessOptions { Width = 320, Height = 200, Fonts = fonts, Render = false, Accessibility = true });
        var (code, log) = AccessibilityTests.RunAtSpi(host, "links");
        await Assert.That(code).IsEqualTo(0).Because(log);
        await Assert.That(got).Contains(Msg.Remove);
    }
}
