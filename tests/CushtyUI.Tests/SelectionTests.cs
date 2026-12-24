using System.Globalization;
using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Imaging;
using CushtyUI.Platform;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;
using SceneT = CushtyUI.Scene.Scene;

namespace CushtyUI.Tests;

/// <summary>
/// Selectable text: pointer and keyboard selection across labels and paragraphs, copy, and its semantics.
/// </summary>
public class SelectionTests
{
    private const string First = "Alpha beta gamma";
    private const string Para = "Read the release notes before you upgrade.";
    private const string Last = "Last line";

    private static void Render(Ui<Msg> ui)
    {
        ui.Root.Pad(8).Gap(8).AlignItems(Align.Start);
        using (ui.Column().Id(1).Gap(6).Selectable())
        {
            ui.Text(First).Id(10);
            using (ui.Paragraph().Id(11).Width(160).Wrap())
            {
                ui.Span("Read the ");
                ui.Span("release notes").Underline().OnClick(Msg.Toggle);
                ui.Span(" before you upgrade.");
            }

            ui.Text(Last).Id(12);
        }

        ui.Text("Not selectable").Id(2);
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
            Host = new HeadlessHost(App,
                new HeadlessOptions { Width = 360, Height = 260, Fonts = Fonts, Render = false });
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
            Host.Compositor.TryGetBounds(visual, Host.Now, out RectF bounds);
            return bounds;
        }

        // The point at character index i of a single-line text element, halfway down.
        public Vector2 At(int visual, int index)
        {
            RectF bounds = Bounds(visual);
            Text.TextLayout layout = Tree.GetTextLayout(visual)!;
            int line = layout.LineOf(index);
            return new Vector2(bounds.X + layout.CaretX(index, line),
                bounds.Y + layout.Lines[line].Top + layout.Lines[line].Height / 2);
        }

        public string Selected()
        {
            char[] buffer = [];
            int length = Tree.GetSelectedText(ref buffer);
            return new string(buffer, 0, length);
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
        using var fixture = new Fixture();
        Vector2 from = fixture.At(fixture.Label, 6), to = fixture.At(fixture.Paragraph, 4);
        fixture.Host.DragTo(from.X, from.Y, to.X, to.Y);
        await Assert.That(fixture.Selected()).IsEqualTo("beta gamma\nRead");
        await Assert.That(fixture.Tree.SelectionOf(fixture.Label)).IsEqualTo((6, First.Length));
        await Assert.That(fixture.Tree.SelectionOf(fixture.Paragraph)).IsEqualTo((0, 4));
        await Assert.That(fixture.Tree.SelectionOf(fixture.LastLabel)).IsEqualTo((0, 0));
        fixture.Host.Settle();
        var rects = new Vector4[8];
        // The label: its selected glyphs and a sliver for the break; the paragraph: "Read".
        await Assert.That(fixture.Host.Compositor.GetTextRects(fixture.Label, CommandKind.SelectRect, rects))
            .IsEqualTo(2);
        await Assert.That(fixture.Host.Compositor.GetTextRects(fixture.Paragraph, CommandKind.SelectRect, rects))
            .IsEqualTo(1);
        await Assert.That(MathF.Abs(rects[0].X)).IsLessThan(1f); // "Read" starts at the paragraph's left edge
        await Assert.That(fixture.Got).IsEmpty();
    }

    // A paragraph marked Selectable() inside a Selectable() reader, as a markdown reader marks each of its blocks:
    // a drag begun inside one selects on into the next, as one begun at the reader's edge did. The paragraph's own
    // Selectable() kept the selection inside it.
    [Test]
    public async Task ADragFromInsideASelectableParagraphSelectsOnIntoTheNext()
    {
        using var fixture = new Fixture(ui =>
        {
            ui.Root.Pad(8).Gap(8).AlignItems(Align.Start);
            using (ui.Column().Id(1).Gap(6).Selectable())
            {
                ui.Text(First).Id(10).Selectable();
                ui.Text(Para).Id(11).Width(160).Wrap().Selectable();
                ui.Text(Last).Id(12).Selectable();
            }
        });
        Vector2 from = fixture.At(fixture.Label, 6), to = fixture.At(fixture.LastLabel, 4);
        fixture.Host.DragTo(from.X, from.Y, to.X, to.Y);
        await Assert.That(fixture.Selected()).IsEqualTo("beta gamma\n" + Para + "\nLast");
    }

    [Test]
    public async Task DraggingBackwardsSelectsTheSameText()
    {
        using var fixture = new Fixture();
        Vector2 from = fixture.At(fixture.LastLabel, 4), to = fixture.At(fixture.Label, 6);
        fixture.Host.DragTo(from.X, from.Y, to.X, to.Y);
        await Assert.That(fixture.Selected()).IsEqualTo("beta gamma\n" + Para + "\nLast");
        (int av, int anchorIndex, int fv, int fi) = fixture.Tree.TextSelection;
        await Assert.That((av, anchorIndex, fv, fi)).IsEqualTo((fixture.LastLabel, 4, fixture.Label, 6));
    }

    [Test]
    public async Task DoubleClickSelectsAWordAndTripleClickTheParagraph()
    {
        using var fixture = new Fixture();
        Vector2 wordPoint = fixture.At(fixture.Label, 8);
        fixture.Host.Click(wordPoint.X, wordPoint.Y, clicks: 2);
        string word = WordBoundaries.PlatformStyle == WordStyle.Windows ? "beta " : "beta"; // Windows: and the space
        await Assert.That(fixture.Selected()).IsEqualTo(word);
        fixture.Host.Click(wordPoint.X, wordPoint.Y, clicks: 3);
        await Assert.That(fixture.Selected()).IsEqualTo(First);
        Vector2 paragraphPoint = fixture.At(fixture.Paragraph, 2);
        fixture.Host.Click(paragraphPoint.X, paragraphPoint.Y, clicks: 3);
        await Assert.That(fixture.Selected()).IsEqualTo(Para);
    }

    [Test]
    public async Task ShiftClickAndShiftArrowsExtendTheSelection()
    {
        using var fixture = new Fixture();
        Vector2 start = fixture.At(fixture.Label, 0), end = fixture.At(fixture.Label, 5);
        fixture.Host.Click(start.X, start.Y);
        await Assert.That(fixture.Tree.HasTextSelection).IsFalse();
        fixture.Host.Click(end.X, end.Y, KeyModifiers.Shift);
        await Assert.That(fixture.Selected()).IsEqualTo("Alpha");
        fixture.Host.Key(Keys.Right, KeyModifiers.Shift);
        await Assert.That(fixture.Selected()).IsEqualTo("Alpha ");
        fixture.Host.Key(Keys.Right, KeyModifiers.Shift | KeyModifiers.Ctrl);
        bool mac = WordBoundaries.PlatformStyle == WordStyle.MacOS;
        await Assert.That(fixture.Selected()).IsEqualTo(mac ? "Alpha beta" : "Alpha beta ");
        fixture.Host.Key(Keys.End, KeyModifiers.Shift);
        await Assert.That(fixture.Selected()).IsEqualTo(First);
        // Down goes to the next text element, at the same x.
        fixture.Host.Key(Keys.Down, KeyModifiers.Shift);
        (_, _, int fv, int fi) = fixture.Tree.TextSelection;
        await Assert.That(fv).IsEqualTo(fixture.Paragraph);
        await Assert.That(fi).IsGreaterThan(0);
        fixture.Host.Key(Keys.Left, KeyModifiers.Shift);
        await Assert.That(fixture.Tree.TextSelection.Focus).IsEqualTo(fi - 1);
    }

    [Test]
    public async Task CtrlASelectsTheElementAndCtrlCCopiesIt()
    {
        using var fixture = new Fixture();
        Vector2 point = fixture.At(fixture.Label, 3);
        fixture.Host.Click(point.X, point.Y);
        fixture.Host.Key('a', KeyModifiers.Ctrl);
        await Assert.That(fixture.Selected()).IsEqualTo(First + "\n" + Para + "\n" + Last);
        fixture.Host.Key('c', KeyModifiers.Ctrl);
        await Assert.That(fixture.Host.TextInput.Clipboard).IsEqualTo(First + "\n" + Para + "\n" + Last);
        // HTML beside it, the spans' decorations kept.
        await Assert.That(fixture.Host.TextInput.ClipboardHtml)
            .IsEqualTo("<p>Alpha beta gamma</p><p>Read the <u>release notes</u> before you upgrade.</p>"
                + "<p>Last line</p>");
        // A selection inside one span: just that part.
        Vector2 start = fixture.At(fixture.Paragraph, 2), end = fixture.At(fixture.Paragraph, 8);
        fixture.Host.Click(start.X, start.Y);
        fixture.Host.Click(end.X, end.Y, KeyModifiers.Shift);
        fixture.Host.Key('c', KeyModifiers.Ctrl);
        await Assert.That(fixture.Host.TextInput.ClipboardHtml).IsEqualTo("<p>ad the</p>");
        for (int i = 0; i < 4; i++)
        {
            fixture.Host.Key(Keys.Right, KeyModifiers.Shift);
        }

        fixture.Host.Key('c', KeyModifiers.Ctrl);
        await Assert.That(fixture.Host.TextInput.ClipboardHtml).IsEqualTo("<p>ad the <u>rel</u></p>");
    }

    // A document that shows only the lines on screen can't let the tree select all of it or copy only what it
    // shows: OnSelectAll and OnCopy give Ctrl+A and Ctrl+C to the app, from text in a Selectable() inside too.
    [Test]
    public async Task OnSelectAllAndOnCopyGiveTheKeysToTheApp()
    {
        using var fixture = new Fixture(ui =>
        {
            ui.Root.Pad(8).Gap(8).AlignItems(Align.Start);
            using (ui.Column().Id(1).Selectable().OnSelectAll(Msg.Toggle).OnCopy(Msg.Inner))
            {
                ui.Text(First).Id(10);
                using (ui.Column().Id(11).Selectable())
                {
                    ui.Text(Last).Id(12);
                }
            }
        });
        Vector2 point = fixture.At(fixture.Label, 3);
        fixture.Host.Click(point.X, point.Y);
        fixture.Host.Key('a', KeyModifiers.Ctrl);
        await Assert.That(string.Join(' ', fixture.Got)).IsEqualTo("Toggle");
        await Assert.That(fixture.Selected()).IsEqualTo("");

        // Ctrl+C with a part selected, and with nothing: the app's message, the clipboard left alone.
        fixture.Host.Key(Keys.Right, KeyModifiers.Shift);
        fixture.Host.Key('c', KeyModifiers.Ctrl);
        fixture.Host.Click(point.X, point.Y);
        fixture.Host.Key('c', KeyModifiers.Ctrl);
        await Assert.That(string.Join(' ', fixture.Got)).IsEqualTo("Toggle Inner Inner");
        await Assert.That(fixture.Host.TextInput.Clipboard).IsEqualTo("");

        // In the Selectable() inside it, the keys still go to the one around it that takes them.
        int inner = fixture.Tree.FindChild(fixture.Tree.FindChild(fixture.Column, 11), 12);
        Vector2 lower = fixture.At(inner, 2);
        fixture.Host.Click(lower.X, lower.Y);
        fixture.Host.Key('a', KeyModifiers.Ctrl);
        await Assert.That(fixture.Got[^1]).IsEqualTo(Msg.Toggle);
        await Assert.That(fixture.Got.Count).IsEqualTo(4);
    }

    private static readonly KeyState ViewKeys = new();

    // A press in selectable text inside a Focusable() view focused nothing, so the view's OnKey heard no more keys:
    // the press focuses the view, as a browser focuses a tabindex section, and its keys go on working.
    [Test]
    public async Task APressInTheTextFocusesTheViewAroundIt()
    {
        using var fixture = new Fixture(ui =>
        {
            ui.Root.Pad(8).Gap(8).AlignItems(Align.Start);
            using (ui.Column().Id(5).Pad(8).Focusable().OnKey(ViewKeys, Msg.Remove))
            {
                using (ui.Column().Id(1).Selectable())
                {
                    ui.Text(First).Id(10);
                }
            }

            ui.Text("Not selectable").Id(2);
        });
        int view = fixture.Tree.FindChild(ElementTree<Msg>.RootVisualId, 5);
        int column = fixture.Tree.FindChild(view, 1);
        int label = fixture.Tree.FindChild(column, 10);
        RectF bounds = fixture.Bounds(label);
        float middle = bounds.Y + (bounds.Height / 2);
        fixture.Host.DragTo(bounds.X + 2, middle, bounds.X + 40, middle);
        await Assert.That(fixture.Selected()).IsNotEqualTo("");
        await Assert.That(fixture.Tree.FocusedVisualId).IsEqualTo(view);
        await Assert.That(fixture.Tree.FocusRingShown).IsFalse();
        fixture.Host.Key(Keys.Escape);
        await Assert.That(string.Join(' ', fixture.Got)).IsEqualTo("Remove");
        await Assert.That(ViewKeys.Key).IsEqualTo(Keys.Escape);

        // With nothing focusable around it, a press in the text still leaves nothing focused.
        using var plain = new Fixture();
        Vector2 point = plain.At(plain.Label, 3);
        plain.Host.Click(point.X, point.Y);
        await Assert.That(plain.Tree.FocusedVisualId).IsEqualTo(-1);
    }

    private static bool s_menuShown;

    // A press on a button, or anywhere in a menu, cleared the selection before the click ran, so a menu's Copy read
    // nothing: the selection stays through it, as a browser keeps the page's. A press on nothing that takes a click,
    // and a link in the text, still clear it.
    [Test]
    public async Task APressOnAButtonOrInAMenuKeepsTheSelection()
    {
        s_menuShown = false;
        using var fixture = new Fixture(ui =>
        {
            ui.Root.Pad(8).Gap(8).AlignItems(Align.Start);
            using (ui.Column().Id(1).Selectable().OnContextMenu(Msg.Remove))
            {
                ui.Text(First).Id(10);
                if (s_menuShown)
                {
                    using (ui.ContextMenu().Id("menu"))
                    {
                        ui.Text("Copy").Id(1).PadX(8).PadY(4).OnClick(Msg.Inner);
                        ui.Text("Not an item").Id(2).PadX(8).PadY(4);
                    }
                }
            }

            ui.Text("Not selectable").Id(2);
            ui.Text("Copy all").Id(3).PadX(8).PadY(4).OnClick(Msg.Toggle);
        });
        Vector2 start = fixture.At(fixture.Label, 0), end = fixture.At(fixture.Label, 5);
        fixture.Host.DragTo(start.X, start.Y, end.X, end.Y);
        await Assert.That(fixture.Selected()).IsEqualTo("Alpha");

        // A button outside the text: its click runs and the selection is still there.
        RectF button = fixture.Bounds(fixture.Tree.FindChild(ElementTree<Msg>.RootVisualId, 3));
        fixture.Host.Click(button.X + 4, button.Y + 4);
        await Assert.That(fixture.Got).Contains(Msg.Toggle);
        await Assert.That(fixture.Selected()).IsEqualTo("Alpha");

        // The menu's item and its other parts.
        fixture.Host.ContextClick(end.X, end.Y);
        await Assert.That(fixture.Got).Contains(Msg.Remove);
        await Assert.That(fixture.Selected()).IsEqualTo("Alpha");
        s_menuShown = true;
        fixture.App.Rerender();
        fixture.Host.Settle();
        RectF other = fixture.Host.Find("Not an item").Bounds;
        fixture.Host.Click(other.X + 4, other.Y + 4);
        await Assert.That(fixture.Selected()).IsEqualTo("Alpha");
        RectF item = fixture.Host.Find("Copy").Bounds;
        fixture.Host.Click(item.X + 4, item.Y + 4);
        await Assert.That(fixture.Got).Contains(Msg.Inner);
        await Assert.That(fixture.Selected()).IsEqualTo("Alpha");

        // Plain text outside clears it, as before.
        s_menuShown = false;
        fixture.App.Rerender();
        fixture.Host.Settle();
        RectF outside = fixture.Bounds(fixture.Outside);
        fixture.Host.Click(outside.X + 4, outside.Y + 4);
        await Assert.That(fixture.Tree.HasTextSelection).IsFalse();
    }

    [Test]
    public async Task AClickOnALinkActivatesItAndAClickOutsideClears()
    {
        using var fixture = new Fixture();
        Vector2 start = fixture.At(fixture.Label, 0), end = fixture.At(fixture.Label, 5);
        fixture.Host.DragTo(start.X, start.Y, end.X, end.Y);
        await Assert.That(fixture.Selected()).IsEqualTo("Alpha");
        // "release notes" is characters 9..22 of the paragraph.
        Vector2 link = fixture.At(fixture.Paragraph, 11);
        fixture.Host.Click(link.X, link.Y);
        await Assert.That(fixture.Got).Contains(Msg.Toggle);
        await Assert.That(fixture.Tree.HasTextSelection).IsFalse();
        fixture.Host.DragTo(start.X, start.Y, end.X, end.Y);
        RectF outside = fixture.Bounds(fixture.Outside);
        fixture.Host.Click(outside.X + 4, outside.Y + 4);
        await Assert.That(fixture.Tree.HasTextSelection).IsFalse();
        await Assert.That(fixture.Tree.SelectionOf(fixture.Label)).IsEqualTo((0, 0));
        fixture.Host.Settle();
        await Assert.That(fixture.Host.Compositor.GetTextRects(fixture.Label, CommandKind.SelectRect, new Vector4[4]))
            .IsEqualTo(0);
    }

    [Test]
    public async Task TextOutsideASelectableElementIsNotSelected()
    {
        using var fixture = new Fixture();
        RectF bounds = fixture.Bounds(fixture.Outside);
        float middle = bounds.Y + bounds.Height / 2;
        fixture.Host.DragTo(bounds.X + 2, middle, bounds.X + bounds.Width - 2, middle);
        await Assert.That(fixture.Tree.HasTextSelection).IsFalse();
    }

    [Test]
    public async Task EveryPointHitsTheNearestGraphemeBoundary()
    {
        const string Mixed = "Café \U0001F468‍\U0001F469‍\U0001F467 \U0001F1EC\U0001F1E7 ab שלום x";
        using var fixture = new Fixture(ui =>
        {
            ui.Root.Pad(8);
            using (ui.Column().Id(1).Selectable())
            {
                ui.Text(Mixed).Id(10);
            }
        });
        int[] starts = StringInfo.ParseCombiningCharacters(Mixed);
        var boundaries = new HashSet<int>(starts) { Mixed.Length };
        RectF bounds = fixture.Bounds(fixture.Label);
        Text.TextLayout layout = fixture.Tree.GetTextLayout(fixture.Label)!;
        float y = bounds.Y + bounds.Height / 2;
        var seen = new HashSet<int>();
        RectF column = fixture.Bounds(fixture.Column); // a press outside the Selectable element clears instead
        for (float x = column.X; x < column.X + column.Width; x += 0.5f)
        {
            fixture.Host.Click(x, y);
            int at = fixture.Tree.TextSelection.Focus;
            await Assert.That(boundaries).Contains(at).Because($"x {x - bounds.X}: {at}");
            seen.Add(at);
            // Nearest: no boundary is closer to x than the chosen one. Where the direction changes a boundary is
            // at two places (after the character before it, before the one after it); either counts. A quarter pixel
            // allows for the element's origin, which is rounded to the pixel grid.
            float lx = x - bounds.X, chosen = Distance(layout, at, lx);
            foreach (int bd in boundaries)
            {
                await Assert.That(Distance(layout, bd, lx)).IsGreaterThanOrEqualTo(chosen - 0.25f)
                    .Because($"x {lx}: {at} vs {bd}");
            }
        }

        await Assert.That(seen.Count).IsEqualTo(boundaries.Count);
    }

    private static float Distance(Text.TextLayout layout, int boundary, float x)
    {
        float nearest = MathF.Abs(layout.CaretX(boundary, 0) - x);
        foreach (Text.LayoutGlyph glyph in layout.Glyphs)
        {
            if (glyph.Cluster >= boundary)
            {
                continue;
            }

            int next = int.MaxValue; // the glyph's character ends at the boundary if no glyph starts between
            foreach (Text.LayoutGlyph other in layout.Glyphs)
            {
                if (other.Cluster > glyph.Cluster && other.Cluster < next)
                {
                    next = other.Cluster;
                }
            }

            if (Math.Min(next, layout.Text.Length) != boundary)
            {
                continue;
            }

            float edge = (glyph.Level & 1) == 0 ? glyph.X + glyph.Advance : glyph.X;
            nearest = MathF.Min(nearest, MathF.Abs(edge - x));
        }

        return nearest;
    }

    [Test]
    public async Task TheSelectionIsInTheSemanticTree()
    {
        using var fixture = new Fixture();
        Vector2 from = fixture.At(fixture.Label, 6), to = fixture.At(fixture.Paragraph, 4);
        fixture.Host.DragTo(from.X, from.Y, to.X, to.Y);
        IReadOnlyList<SemanticNode> nodes = fixture.Tree.GetSemantics();
        SemanticNode label = nodes.First(node => node.Name == First);
        await Assert.That(label.Is(SemanticState.SelectableText)).IsTrue();
        await Assert.That((label.Anchor, label.Caret)).IsEqualTo((6, First.Length));
        SemanticNode para = nodes.First(node => node.Name == Para);
        await Assert.That((para.Anchor, para.Caret)).IsEqualTo((0, 4));
        SemanticNode outside = nodes.First(node => node.Name == "Not selectable");
        await Assert.That(outside.Is(SemanticState.SelectableText)).IsFalse();
    }

    [Test, NotInParallel("atspi")]
    public async Task AScreenReaderSeesTheSelection()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("AT-SPI is Linux only");
        }

        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(Render);
        using var host = new HeadlessHost(app, new HeadlessOptions
        {
            Width = 360,
            Height = 260,
            Fonts = fonts,
            Render = false,
            Accessibility = true,
        });
        host.Settle();
        int column = app.Tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        int label = app.Tree.FindChild(column, 10), para = app.Tree.FindChild(column, 11);
        Vector2 from = PointAt(host, app, label, 6), to = PointAt(host, app, para, 4);
        host.DragTo(from.X, from.Y, to.X, to.Y);
        var (code, log) = AccessibilityTests.RunAtSpi(host, "selection");
        await Assert.That(code).IsEqualTo(0).Because(log);
    }

    private static Vector2 PointAt(HeadlessHost host, SceneApp app, int visual, int index)
    {
        host.Compositor.TryGetBounds(visual, host.Now, out RectF bounds);
        Text.TextLayout layout = app.Tree.GetTextLayout(visual)!;
        int line = layout.LineOf(index);
        return new Vector2(bounds.X + layout.CaretX(index, line),
            bounds.Y + layout.Lines[line].Top + layout.Lines[line].Height / 2);
    }

    [Test]
    public async Task TheSelectionFollowsTextThatChanges()
    {
        string first = First;
        using var fixture = new Fixture(ui =>
        {
            ui.Root.Pad(8);
            using (ui.Column().Id(1).Selectable())
            {
                ui.Text(first).Id(10);
            }
        });
        Vector2 start = fixture.At(fixture.Label, 6), end = fixture.At(fixture.Label, First.Length);
        fixture.Host.DragTo(start.X, start.Y, end.X, end.Y);
        await Assert.That(fixture.Selected()).IsEqualTo("beta gamma");
        first = "Alpha be";
        fixture.App.Rerender();
        fixture.Host.Settle();
        await Assert.That(fixture.Selected()).IsEqualTo("be");
        await Assert.That(fixture.Host.Compositor.GetTextRects(fixture.Label, CommandKind.SelectRect, new Vector4[4]))
            .IsEqualTo(1);
    }

    // ---- Select all in static text by key ---------------------------------------------------------------------------

    [Test]
    public async Task SelectAllKeyedSelectsTheWholeSelectableText()
    {
        var tree = new ElementTree<Msg>(new CompositorSink()) { Shaper = new FakeShaper() };
        var ui = new Ui<Msg>();
        ui.Reset(400, 200);
        ui.Text("Above").Id(9);
        using (ui.Column().Id("body").Selectable())
        {
            ui.Text("First line").Id(1);
            using (ui.Column().Id(2))
            {
                ui.Text("Second line").Id(1);
            }
        }

        tree.Update(ui, 0);
        var buffer = new char[16];
        await Assert.That(tree.SelectAllById("nothing")).IsFalse();
        await Assert.That(tree.SelectAllById("body")).IsTrue();
        int length = tree.GetSelectedText(ref buffer); // it may grow the buffer
        string text = new(buffer, 0, length);
        await Assert.That(text).Contains("First line");
        await Assert.That(text).Contains("Second line");
        await Assert.That(text).DoesNotContain("Above");
    }

    // A context menu's Select all on a text field or a rich-text editor selects its own text, by its key or the key of
    // a box round it.
    [Test]
    public async Task SelectAllKeyedSelectsAFieldsText()
    {
        var tree = new ElementTree<Msg>(new CompositorSink()) { Shaper = new FakeShaper() };
        var ui = new Ui<Msg>();
        var name = new TextEditor("Grace Hopper");
        var notes = new RichTextState("Compilers and COBOL");
        var path = new TextEditor("/archive/one.7z");
        ui.Reset(400, 200);
        ui.TextField(name).Id("name").Width(200).Label("Name");
        ui.RichTextEditor(notes, Msg.Toggle).Id("notes").Size(200, 60).Label("Notes");
        using (ui.Row().Id("path-row"))
        {
            ui.TextField(path).Id(1).Width(200).Label("Path");
        }

        tree.Update(ui, 0);
        await Assert.That(tree.SelectAllById("name")).IsTrue();
        await Assert.That(name.SelectedText.ToString()).IsEqualTo("Grace Hopper");
        await Assert.That(tree.SelectAllById("notes")).IsTrue();
        await Assert.That((notes.SelectionStart, notes.SelectionEnd)).IsEqualTo((0, notes.Length));
        await Assert.That(tree.SelectAllById("path-row")).IsTrue();
        await Assert.That(path.SelectedText.ToString()).IsEqualTo("/archive/one.7z");
    }
}
