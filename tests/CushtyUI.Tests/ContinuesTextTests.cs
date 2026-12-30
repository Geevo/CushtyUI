using CushtyUI.Hosting;
using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI.Tests;

// Paragraph(...).ContinuesText(): paragraphs drawn apart that are one text to select, copy and read aloud.
public class ContinuesTextTests
{
    private const string First = "  one\ntwo\n";
    private const string Second = "    three link\nfour";
    private const string Third = "five ";
    private const string Whole = First + "\n" + Second + "\n" + Third;

    private static void Pieces(Ui<Msg> ui, bool joined)
    {
        ui.Paragraph(new StyledText(First, []), [], id: 1);
        using (ui.Paragraph(id: 2).ContinuesText(joined))
        {
            ui.Span("    three ");
            ui.Span("link").OnClick(Msg.Toggle).Bold();
            ui.Span("\nfour");
        }

        ui.Paragraph(new StyledText(Third, []), [], id: 3).ContinuesText(joined);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly FontLibrary _fonts = Headless.BundledFonts();
        private readonly SceneApp _app;
        public readonly HeadlessHost Host;

        public Fixture(Action<Ui<Msg>> render, int height = 400)
        {
            _app = new SceneApp(ui =>
            {
                using (ui.Column(id: 1).Pad(8).Gap(6).AlignItems(Align.Start).Selectable())
                {
                    render(ui);
                }
            }, _ => { });
            var options = new HeadlessOptions { Width = 360, Height = height, Fonts = _fonts, Render = false };
            Host = new HeadlessHost(_app, options);
            Host.Settle();
        }

        public ElementTree<Msg> Tree => _app.Tree;

        public int Visual(int id) => Tree.FindChild(Tree.FindChild(ElementTree<Msg>.RootVisualId, 1), id);

        public RectF PlaceOf(int id)
        {
            Host.Compositor.TryGetPresented(Visual(id), Host.Now, out RectF bounds, out _);
            return bounds;
        }

        public string TripleClick(int id)
        {
            RectF bounds = PlaceOf(id);
            Host.Click(bounds.X + 12, bounds.Y + 8, clicks: 3);
            return Copied();
        }

        public string Copied()
        {
            Host.Key('c', KeyModifiers.Ctrl);
            return Host.TextInput.Clipboard;
        }

        public string Html()
        {
            Copied();
            return Host.TextInput.ClipboardHtml;
        }

        public List<SemanticNode> Texts() => [.. Host.Semantics().Where(node => node.Role == Role.Text)];

        public void Rerender()
        {
            _app.Rerender();
            Host.Settle();
        }

        public void Dispose()
        {
            Host.Dispose();
            _fonts.Dispose();
        }
    }

    private static Fixture Joined() => new(ui =>
    {
        ui.Text("Before", id: 10);
        Pieces(ui, joined: true);
        ui.Text("After", id: 11);
    });

    // A triple click in any piece selects the text from its first piece to its last, and no more.
    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    public async Task ATripleClickSelectsEveryPiece(int piece)
    {
        using Fixture fixture = Joined();
        await Assert.That(fixture.TripleClick(piece)).IsEqualTo(Whole);
        await Assert.That(fixture.TripleClick(10)).IsEqualTo("Before");
    }

    // Held after a triple click and dragged on, the selection grows by whole texts, down and up, and keeps the first
    // whole; Shift+click then ends it where it clicks.
    [Test]
    public async Task DraggedOnAfterATripleClickItTakesWholeTexts()
    {
        using Fixture fixture = Joined();
        RectF second = fixture.PlaceOf(2);
        RectF after = fixture.PlaceOf(11);
        RectF before = fixture.PlaceOf(10);
        fixture.Host.PointerDown(second.X + 12, second.Y + 8, clicks: 3);
        fixture.Host.PointerMove(after.X + 2, after.Y + 8);
        await Assert.That(fixture.Copied()).IsEqualTo(Whole + "\nAfter");
        fixture.Host.PointerMove(before.X + 20, before.Y + 8);
        await Assert.That(fixture.Copied()).IsEqualTo("Before\n" + Whole);
        fixture.Host.PointerMove(second.X + 12, second.Y + 8);
        fixture.Host.PointerUp(second.X + 12, second.Y + 8);
        await Assert.That(fixture.Copied()).IsEqualTo(Whole);

        fixture.Host.PointerDown(before.X + 2, before.Y + 8, clicks: 3);
        fixture.Host.PointerMove(second.X + 12, second.Y + 8);
        await Assert.That(fixture.Copied()).IsEqualTo("Before\n" + Whole);
        fixture.Host.PointerUp(second.X + 12, second.Y + 8);

        fixture.TripleClick(3);
        fixture.Host.Click(after.Right, after.Y + 8, KeyModifiers.Shift);
        await Assert.That(fixture.Copied()).IsEqualTo(Whole + "\nAfter");
    }

    // The clipboard's HTML has one paragraph for the text, a line break where two pieces meet, so nothing pasted into
    // shows a gap there; its plain text is what it was.
    [Test]
    public async Task ItIsCopiedAsOneParagraph()
    {
        using Fixture fixture = Joined();
        fixture.TripleClick(2);
        string html = fixture.Html();
        await Assert.That(html)
            .IsEqualTo("<p>  one<br>two<br><br>    three <b>link</b><br>four<br>five </p>");
        fixture.Host.Key('a', KeyModifiers.Ctrl);
        await Assert.That(fixture.Copied()).IsEqualTo("Before\n" + Whole + "\nAfter");
        await Assert.That(fixture.Html()).IsEqualTo("<p>Before</p>" + html + "<p>After</p>");

        // Begun in the last piece, there is nothing before it to go on from.
        RectF third = fixture.PlaceOf(3);
        fixture.Host.DragTo(third.X, third.Y + 8, third.X + 300, third.Y + 8);
        await Assert.That(fixture.Html()).IsEqualTo("<p>five </p>");
    }

    // A screen reader has one text, its blank line and indent where two pieces meet still in it, with the link of a
    // later piece in its place in the whole.
    [Test]
    public async Task ItIsReadAsOneText()
    {
        using Fixture fixture = Joined();
        List<SemanticNode> texts = fixture.Texts();
        await Assert.That(string.Join("|", texts.Select(node => node.Name)))
            .IsEqualTo("Before|" + Whole.Trim() + "|After");
        SemanticNode link = fixture.Host.Find("link", Role.Link);
        await Assert.That(texts[1].Name[link.LinkStart..link.LinkEnd]).IsEqualTo("link");
        await Assert.That(fixture.Host.Semantics()[link.Parent].VisualId).IsEqualTo(texts[1].VisualId);

        // It is round all of its pieces, asked for alone too, as a bridge does each frame.
        RectF all = fixture.PlaceOf(1).Union(fixture.PlaceOf(2)).Union(fixture.PlaceOf(3));
        var bounds = new RectF[1];
        fixture.Tree.TryGetBounds([texts[1].VisualId], bounds);
        await Assert.That(texts[1].Bounds).IsEqualTo(all);
        await Assert.That(bounds[0]).IsEqualTo(all);
        await Assert.That(texts[1].Is(SemanticState.Visible)).IsTrue();
    }

    // What is selected is told by its place in the whole text, whichever piece it's in, and which way it was selected.
    [Test]
    public async Task ItsSelectionIsReadInTheWholeText()
    {
        using Fixture fixture = Joined();
        string name = Whole.Trim();
        RectF second = fixture.PlaceOf(2);
        RectF third = fixture.PlaceOf(3);
        fixture.Host.DragTo(second.X, second.Bottom - 6, third.X + 300, third.Y + 8);
        SemanticNode down = fixture.Texts()[1];
        await Assert.That(name[down.Anchor..down.Caret]).IsEqualTo("four\nfive");
        fixture.Host.DragTo(third.X + 300, third.Y + 8, second.X, second.Bottom - 6);
        SemanticNode up = fixture.Texts()[1];
        await Assert.That((up.Anchor, up.Caret)).IsEqualTo((down.Caret, down.Anchor));
    }

    // Partly scrolled away, it is where what shows of it is, as one long paragraph would be.
    [Test]
    public async Task ScrolledItIsWhereWhatShowsOfItIs()
    {
        using var fixture = new Fixture(ui =>
        {
            using (ui.Column(id: 20).Height(60).FillWidth().ScrollY())
            {
                Pieces(ui, joined: true);
            }
        });
        RectF view = fixture.PlaceOf(20);
        fixture.Host.Wheel(view.X + 50, view.Y + 30, 0, 60);
        fixture.Host.Settle();
        SemanticNode text = fixture.Texts()[0];
        await Assert.That(text.Is(SemanticState.Visible)).IsTrue();
        await Assert.That(text.Name).IsEqualTo(Whole.Trim());
        await Assert.That(fixture.PlaceOf(1).Bottom).IsLessThanOrEqualTo(view.Y);
        await Assert.That(text.Bounds.Y).IsGreaterThanOrEqualTo(view.Y);
        await Assert.That(text.Bounds.Bottom).IsLessThanOrEqualTo(view.Bottom);
    }

    // What takes its name from its words has them as one text.
    [Test]
    public async Task ARowNamedByItsWordsHasThemAsOneText()
    {
        using var fixture = new Fixture(ui =>
        {
            using (ui.Column(id: 20, role: Role.Option))
            {
                ui.Text("Code:");
                Pieces(ui, joined: true);
            }
        });
        string name = fixture.Host.Semantics().First(node => node.Role == Role.Option).Name;
        await Assert.That(name).IsEqualTo("Code: " + Whole.Trim());
    }

    // With no paragraph straight before it, or where either is a control or a heading, the mark does nothing.
    [Test]
    public async Task WithNoParagraphStraightBeforeItItIsATextOfItsOwn()
    {
        using var fixture = new Fixture(ui =>
        {
            ui.Paragraph(new StyledText("first", []), [], id: 1).ContinuesText();
            ui.Text("label", id: 2);
            ui.Paragraph(new StyledText("after a label", []), [], id: 3).ContinuesText();
            ui.Box(id: 4).Size(20, 4);
            ui.Paragraph(new StyledText("after a box", []), [], id: 5).ContinuesText();
            ui.Paragraph(new StyledText("heading", []), [], id: 6, role: Role.Heading).ContinuesText();
            ui.Paragraph(new StyledText("under it", []), [], id: 7).ContinuesText();
            ui.Paragraph(new StyledText("not asked", []), [], id: 8).ContinuesText(false);
        });
        await Assert.That(fixture.TripleClick(1)).IsEqualTo("first");
        await Assert.That(fixture.TripleClick(3)).IsEqualTo("after a label");
        await Assert.That(fixture.TripleClick(5)).IsEqualTo("after a box");
        await Assert.That(fixture.TripleClick(6)).IsEqualTo("heading");
        await Assert.That(fixture.TripleClick(7)).IsEqualTo("under it");
        await Assert.That(fixture.TripleClick(8)).IsEqualTo("not asked");
        await Assert.That(string.Join("|", fixture.Texts().Select(node => node.Name)))
            .IsEqualTo("first|label|after a label|after a box|under it|not asked");
        fixture.Host.Key('a', KeyModifiers.Ctrl);
        await Assert.That(fixture.Html()).DoesNotContain("<br>");
    }

    // A paragraph that is Selectable() by itself has a selection of its own: the pieces beside it aren't in it.
    [Test]
    public async Task APieceSelectableAloneSelectsOnlyItself()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            ui.Paragraph(new StyledText("above", []), [], id: 1).Selectable();
            ui.Paragraph(new StyledText("below", []), [], id: 2).Selectable().ContinuesText();
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts });
        host.Settle();
        int below = app.Tree.FindChild(ElementTree<Msg>.RootVisualId, 2);
        host.Compositor.TryGetPresented(below, host.Now, out RectF bounds, out _);
        host.Click(bounds.X + 4, bounds.Y + 8, clicks: 3);
        host.Key('c', KeyModifiers.Ctrl);
        await Assert.That(host.TextInput.Clipboard).IsEqualTo("below");
    }

    // In a virtual list, a text whose first rows are scrolled away is the rows that are there, and the page still
    // passes its checks and lists each piece in its tree.
    [Test]
    public async Task InAVirtualListTheRowsThatAreThereAreOneText()
    {
        using var fixture = new Fixture(ui =>
        {
            using (Container<Msg> list = ui.Column(id: 20).Height(200).FillWidth().Virtualize(100, 20))
            {
                foreach (int row in list.RowsOnScreen)
                {
                    ui.Paragraph(new StyledText($"row {row}", []), [], id: row + 1).ContinuesText(row > 0);
                }
            }
        });
        RectF view = fixture.PlaceOf(20);
        fixture.Host.Wheel(view.X + 50, view.Y + 50, 0, 800);
        fixture.Host.Settle();
        SemanticNode text = fixture.Texts().Single();
        fixture.Host.Click(view.X + 20, view.Y + 50, clicks: 3);
        string selected = fixture.Copied();
        await Assert.That(selected).IsEqualTo(text.Name);
        await Assert.That(selected).Contains("row 42\nrow 43");
        await Assert.That(selected).DoesNotContain("row 1\n");
        await Assert.That(fixture.Host.Check()).IsEmpty();
    }

    // Right to left, the pieces keep their own sides and are one text all the same.
    [Test]
    public async Task RightToLeftItIsOneTextToo()
    {
        using var fixture = new Fixture(ui =>
        {
            ui.Paragraph(new StyledText("שלום עולם", []), [], id: 1);
            ui.Paragraph(new StyledText("  שורה שנייה", []), [], id: 2).ContinuesText();
        });
        RectF second = fixture.PlaceOf(2);
        fixture.Host.Click(second.X + (second.Width / 2), second.Y + 8, clicks: 3);
        await Assert.That(fixture.Copied()).IsEqualTo("שלום עולם\n  שורה שנייה");
        await Assert.That(fixture.Html()).IsEqualTo("<p>שלום עולם<br>  שורה שנייה</p>");
        await Assert.That(fixture.Texts().Single().Name).IsEqualTo("שלום עולם\n  שורה שנייה");
    }

    // Taken off again, or its paragraph gone, each is a text of its own from the next render.
    [Test]
    public async Task TakenOffItIsATextOfItsOwnAgain()
    {
        bool joined = true;
        bool middle = true;
        using var fixture = new Fixture(ui =>
        {
            ui.Paragraph(new StyledText("above", []), [], id: 1);
            if (middle)
            {
                ui.Paragraph(new StyledText("between", []), [], id: 2).ContinuesText();
            }

            ui.Paragraph(new StyledText("below", []), [], id: 3).ContinuesText(joined);
        });
        await Assert.That(fixture.TripleClick(3)).IsEqualTo("above\nbetween\nbelow");
        middle = false;
        fixture.Rerender();
        await Assert.That(fixture.TripleClick(3)).IsEqualTo("above\nbelow");
        joined = false;
        fixture.Rerender();
        await Assert.That(fixture.TripleClick(3)).IsEqualTo("below");
        await Assert.That(string.Join("|", fixture.Texts().Select(node => node.Name))).IsEqualTo("above|below");
    }

    // A script's tree still has each piece by itself, where it is, and check says of them what it says apart.
    [Test]
    public async Task TheTreeStillShowsEachPiece()
    {
        using Fixture fixture = Joined();
        using var output = new StringWriter();
        HeadlessScript.Execute(fixture.Host, new StringReader("tree\n"), output, interactive: false);
        string said = output.ToString();
        await Assert.That(said).Contains("Paragraph \"one");
        await Assert.That(said).Contains("Paragraph \"three link");
        await Assert.That(said).Contains("Paragraph \"five");

        using var apart = new Fixture(ui => Pieces(ui, joined: false));
        using var together = new Fixture(ui => Pieces(ui, joined: true));
        await Assert.That(string.Join("\n", together.Host.Check())).IsEqualTo(string.Join("\n", apart.Host.Check()));
    }
}
