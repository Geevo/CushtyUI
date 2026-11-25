using System.Globalization;
using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.Text;
using GpuCs.UI;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

/// <summary>Selectable text: pointer and keyboard selection across labels and paragraphs, copy, and its semantics.</summary>
public class SelectionTests
{
    private const string First = "Alpha beta gamma";
    private const string Para = "Read the release notes before you upgrade.";
    private const string Last = "Last line";

    private static void Render(Ui<Msg> ui)
    {
        ui.Root.Padding(8).Gap(8).AlignItems(Align.Start);
        using (ui.Column().Key(1).Gap(6).Selectable().Begin())
        {
            ui.Text(First).Key(10);
            using (ui.Paragraph().Key(11).Width(160).Wrap().Begin())
            {
                ui.Span("Read the ");
                ui.Span("release notes").Underline().OnClick(Msg.Toggle);
                ui.Span(" before you upgrade.");
            }
            ui.Text(Last).Key(12);
        }
        ui.Text("Not selectable").Key(2);
    }

    private sealed class Fixture : IDisposable
    {
        public readonly FontLibrary Fonts = Headless.BundledFonts();
        public readonly List<Msg> Got = [];
        public readonly SceneApp App;
        public readonly HeadlessHost Host;
        public readonly int Column, Label, Paragraph, LastLabel, Outside;

        public Fixture(Action<Ui<Msg>>? render = null)
        {
            App = new SceneApp(render ?? Render, Got.Add);
            Host = new HeadlessHost(App, new HeadlessOptions { Width = 360, Height = 260, Fonts = Fonts, Render = false });
            Host.Settle();
            ElementTree<Msg> tree = App.Tree;
            Column = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
            Label = tree.FindChild(Column, 10);
            Paragraph = tree.FindChild(Column, 11);
            LastLabel = tree.FindChild(Column, 12);
            Outside = tree.FindChild(ElementTree<Msg>.RootVisualId, 2);
        }

        public ElementTree<Msg> Tree => App.Tree;

        public RectF Bounds(int visual)
        {
            Host.Compositor.TryGetBounds(visual, Host.Now, out RectF r);
            return r;
        }

        // The point at character index i of a single-line text element, halfway down.
        public Vector2 At(int visual, int i)
        {
            RectF r = Bounds(visual);
            Text.TextLayout layout = Tree.GetTextLayout(visual)!;
            int line = layout.LineOf(i);
            return new Vector2(r.X + layout.CaretX(i, line), r.Y + layout.Lines[line].Top + layout.Lines[line].Height / 2);
        }

        public string Selected()
        {
            char[] buffer = [];
            int n = Tree.GetSelectedText(ref buffer);
            return new string(buffer, 0, n);
        }

        public void Dispose()
        {
            Host.Dispose();
            Fonts.Dispose();
        }
    }

    [Test]
    public async Task DraggingSelectsAcrossALabelAndAParagraph()
    {
        using var f = new Fixture();
        Vector2 from = f.At(f.Label, 6), to = f.At(f.Paragraph, 4);
        f.Host.DragTo(from.X, from.Y, to.X, to.Y);
        await Assert.That(f.Selected()).IsEqualTo("beta gamma\nRead");
        await Assert.That(f.Tree.SelectionOf(f.Label)).IsEqualTo((6, First.Length));
        await Assert.That(f.Tree.SelectionOf(f.Paragraph)).IsEqualTo((0, 4));
        await Assert.That(f.Tree.SelectionOf(f.LastLabel)).IsEqualTo((0, 0));
        f.Host.Settle();
        var rects = new Vector4[8];
        // The label: its selected glyphs and a sliver for the break; the paragraph: "Read".
        await Assert.That(f.Host.Compositor.GetTextRects(f.Label, CommandKind.SelectRect, rects)).IsEqualTo(2);
        await Assert.That(f.Host.Compositor.GetTextRects(f.Paragraph, CommandKind.SelectRect, rects)).IsEqualTo(1);
        await Assert.That(MathF.Abs(rects[0].X)).IsLessThan(1f); // "Read" starts at the paragraph's left edge
        await Assert.That(f.Got).IsEmpty();
    }

    [Test]
    public async Task DraggingBackwardsSelectsTheSameText()
    {
        using var f = new Fixture();
        Vector2 from = f.At(f.LastLabel, 4), to = f.At(f.Label, 6);
        f.Host.DragTo(from.X, from.Y, to.X, to.Y);
        await Assert.That(f.Selected()).IsEqualTo("beta gamma\n" + Para + "\nLast");
        (int av, int a, int fv, int fi) = f.Tree.TextSelection;
        await Assert.That((av, a, fv, fi)).IsEqualTo((f.LastLabel, 4, f.Label, 6));
    }

    [Test]
    public async Task DoubleClickSelectsAWordAndTripleClickTheParagraph()
    {
        using var f = new Fixture();
        Vector2 p = f.At(f.Label, 8);
        f.Host.Click(p.X, p.Y, clicks: 2);
        await Assert.That(f.Selected()).IsEqualTo("beta");
        f.Host.Click(p.X, p.Y, clicks: 3);
        await Assert.That(f.Selected()).IsEqualTo(First);
        Vector2 q = f.At(f.Paragraph, 2);
        f.Host.Click(q.X, q.Y, clicks: 3);
        await Assert.That(f.Selected()).IsEqualTo(Para);
    }

    [Test]
    public async Task ShiftClickAndShiftArrowsExtendTheSelection()
    {
        using var f = new Fixture();
        Vector2 p = f.At(f.Label, 0), q = f.At(f.Label, 5);
        f.Host.Click(p.X, p.Y);
        await Assert.That(f.Tree.HasTextSelection).IsFalse();
        f.Host.Click(q.X, q.Y, KeyModifiers.Shift);
        await Assert.That(f.Selected()).IsEqualTo("Alpha");
        f.Host.Key(Keys.Right, KeyModifiers.Shift);
        await Assert.That(f.Selected()).IsEqualTo("Alpha ");
        f.Host.Key(Keys.Right, KeyModifiers.Shift | KeyModifiers.Ctrl);
        await Assert.That(f.Selected()).IsEqualTo("Alpha beta");
        f.Host.Key(Keys.End, KeyModifiers.Shift);
        await Assert.That(f.Selected()).IsEqualTo(First);
        // Down goes to the next text element, at the same x.
        f.Host.Key(Keys.Down, KeyModifiers.Shift);
        (_, _, int fv, int fi) = f.Tree.TextSelection;
        await Assert.That(fv).IsEqualTo(f.Paragraph);
        await Assert.That(fi).IsGreaterThan(0);
        f.Host.Key(Keys.Left, KeyModifiers.Shift);
        await Assert.That(f.Tree.TextSelection.Focus).IsEqualTo(fi - 1);
    }

    [Test]
    public async Task CtrlASelectsTheElementAndCtrlCCopiesIt()
    {
        using var f = new Fixture();
        Vector2 p = f.At(f.Label, 3);
        f.Host.Click(p.X, p.Y);
        f.Host.Key('a', KeyModifiers.Ctrl);
        await Assert.That(f.Selected()).IsEqualTo(First + "\n" + Para + "\n" + Last);
        f.Host.Key('c', KeyModifiers.Ctrl);
        await Assert.That(f.Host.TextInput.Clipboard).IsEqualTo(First + "\n" + Para + "\n" + Last);
        // HTML beside it, the spans' decorations kept.
        await Assert.That(f.Host.TextInput.ClipboardHtml)
            .IsEqualTo("<p>Alpha beta gamma</p><p>Read the <u>release notes</u> before you upgrade.</p><p>Last line</p>");
        // A selection inside one span: just that part.
        Vector2 a = f.At(f.Paragraph, 2), b = f.At(f.Paragraph, 8);
        f.Host.Click(a.X, a.Y);
        f.Host.Click(b.X, b.Y, KeyModifiers.Shift);
        f.Host.Key('c', KeyModifiers.Ctrl);
        await Assert.That(f.Host.TextInput.ClipboardHtml).IsEqualTo("<p>ad the</p>");
        for (int i = 0; i < 4; i++) f.Host.Key(Keys.Right, KeyModifiers.Shift);
        f.Host.Key('c', KeyModifiers.Ctrl);
        await Assert.That(f.Host.TextInput.ClipboardHtml).IsEqualTo("<p>ad the <u>rel</u></p>");
    }

    [Test]
    public async Task AClickOnALinkActivatesItAndAClickOutsideClears()
    {
        using var f = new Fixture();
        Vector2 a = f.At(f.Label, 0), b = f.At(f.Label, 5);
        f.Host.DragTo(a.X, a.Y, b.X, b.Y);
        await Assert.That(f.Selected()).IsEqualTo("Alpha");
        // "release notes" is characters 9..22 of the paragraph.
        Vector2 link = f.At(f.Paragraph, 11);
        f.Host.Click(link.X, link.Y);
        await Assert.That(f.Got).Contains(Msg.Toggle);
        await Assert.That(f.Tree.HasTextSelection).IsFalse();
        f.Host.DragTo(a.X, a.Y, b.X, b.Y);
        RectF outside = f.Bounds(f.Outside);
        f.Host.Click(outside.X + 4, outside.Y + 4);
        await Assert.That(f.Tree.HasTextSelection).IsFalse();
        await Assert.That(f.Tree.SelectionOf(f.Label)).IsEqualTo((0, 0));
        f.Host.Settle();
        await Assert.That(f.Host.Compositor.GetTextRects(f.Label, CommandKind.SelectRect, new Vector4[4])).IsEqualTo(0);
    }

    [Test]
    public async Task TextOutsideASelectableElementIsNotSelected()
    {
        using var f = new Fixture();
        RectF r = f.Bounds(f.Outside);
        f.Host.DragTo(r.X + 2, r.Y + r.Height / 2, r.X + r.Width - 2, r.Y + r.Height / 2);
        await Assert.That(f.Tree.HasTextSelection).IsFalse();
    }

    [Test]
    public async Task EveryPointHitsTheNearestGraphemeBoundary()
    {
        const string text = "Café \U0001F468‍\U0001F469‍\U0001F467 \U0001F1EC\U0001F1E7 ab שלום x";
        using var f = new Fixture(ui =>
        {
            ui.Root.Padding(8);
            using (ui.Column().Key(1).Selectable().Begin()) ui.Text(text).Key(10);
        });
        int[] starts = StringInfo.ParseCombiningCharacters(text);
        var boundaries = new HashSet<int>(starts) { text.Length };
        RectF r = f.Bounds(f.Label);
        Text.TextLayout layout = f.Tree.GetTextLayout(f.Label)!;
        float y = r.Y + r.Height / 2;
        var seen = new HashSet<int>();
        RectF column = f.Bounds(f.Column); // a press outside the Selectable element clears instead
        for (float x = column.X; x < column.X + column.Width; x += 0.5f)
        {
            f.Host.Click(x, y);
            int at = f.Tree.TextSelection.Focus;
            await Assert.That(boundaries).Contains(at).Because($"x {x - r.X}: {at}");
            seen.Add(at);
            // Nearest: no boundary is closer to x than the chosen one. Where the direction changes a boundary is
            // at two places (after the character before it, before the one after it); either counts. A quarter pixel
            // allows for the element's origin, which is rounded to the pixel grid.
            float lx = x - r.X, chosen = Distance(layout, at, lx);
            foreach (int bd in boundaries)
                await Assert.That(Distance(layout, bd, lx)).IsGreaterThanOrEqualTo(chosen - 0.25f).Because($"x {lx}: {at} vs {bd}");
        }
        await Assert.That(seen.Count).IsEqualTo(boundaries.Count);
    }

    private static float Distance(Text.TextLayout layout, int boundary, float x)
    {
        float d = MathF.Abs(layout.CaretX(boundary, 0) - x);
        foreach (Text.LayoutGlyph g in layout.Glyphs)
        {
            if (g.Cluster >= boundary) continue;
            int next = int.MaxValue; // the glyph's character ends at the boundary if no glyph starts between
            foreach (Text.LayoutGlyph h in layout.Glyphs)
                if (h.Cluster > g.Cluster && h.Cluster < next) next = h.Cluster;
            if (Math.Min(next, layout.Text.Length) != boundary) continue;
            float edge = (g.Level & 1) == 0 ? g.X + g.Advance : g.X;
            d = MathF.Min(d, MathF.Abs(edge - x));
        }
        return d;
    }

    [Test]
    public async Task TheSelectionIsInTheSemanticTree()
    {
        using var f = new Fixture();
        Vector2 from = f.At(f.Label, 6), to = f.At(f.Paragraph, 4);
        f.Host.DragTo(from.X, from.Y, to.X, to.Y);
        IReadOnlyList<SemanticNode> nodes = f.Tree.GetSemantics();
        SemanticNode label = nodes.First(n => n.Name == First);
        await Assert.That(label.Is(SemanticState.SelectableText)).IsTrue();
        await Assert.That((label.Anchor, label.Caret)).IsEqualTo((6, First.Length));
        SemanticNode para = nodes.First(n => n.Name == Para);
        await Assert.That((para.Anchor, para.Caret)).IsEqualTo((0, 4));
        SemanticNode outside = nodes.First(n => n.Name == "Not selectable");
        await Assert.That(outside.Is(SemanticState.SelectableText)).IsFalse();
    }

    [Test, NotInParallel("atspi")]
    public async Task AScreenReaderSeesTheSelection()
    {
        if (!OperatingSystem.IsLinux()) Skip.Test("AT-SPI is Linux only");
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(Render);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 360, Height = 260, Fonts = fonts, Render = false, Accessibility = true });
        host.Settle();
        int column = app.Tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        int label = app.Tree.FindChild(column, 10), para = app.Tree.FindChild(column, 11);
        Vector2 from = PointAt(host, app, label, 6), to = PointAt(host, app, para, 4);
        host.DragTo(from.X, from.Y, to.X, to.Y);
        var (code, log) = AccessibilityTests.RunAtSpi(host, "selection");
        await Assert.That(code).IsEqualTo(0).Because(log);
    }

    private static Vector2 PointAt(HeadlessHost host, SceneApp app, int visual, int i)
    {
        host.Compositor.TryGetBounds(visual, host.Now, out RectF r);
        Text.TextLayout layout = app.Tree.GetTextLayout(visual)!;
        int line = layout.LineOf(i);
        return new Vector2(r.X + layout.CaretX(i, line), r.Y + layout.Lines[line].Top + layout.Lines[line].Height / 2);
    }

    [Test]
    public async Task TheSelectionFollowsTextThatChanges()
    {
        string first = First;
        using var f = new Fixture(ui =>
        {
            ui.Root.Padding(8);
            using (ui.Column().Key(1).Selectable().Begin()) ui.Text(first).Key(10);
        });
        Vector2 a = f.At(f.Label, 6), b = f.At(f.Label, First.Length);
        f.Host.DragTo(a.X, a.Y, b.X, b.Y);
        await Assert.That(f.Selected()).IsEqualTo("beta gamma");
        first = "Alpha be";
        f.App.Rerender();
        f.Host.Settle();
        await Assert.That(f.Selected()).IsEqualTo("be");
        await Assert.That(f.Host.Compositor.GetTextRects(f.Label, CommandKind.SelectRect, new Vector4[4])).IsEqualTo(1);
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
}
