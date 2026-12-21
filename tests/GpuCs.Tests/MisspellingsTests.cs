using System.Numerics;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>The misspelled words of a field and a document, checked and marked with no tree round them.</summary>
public class MisspellingsTests
{
    private const int Nothing = -1; // what has the focus

    private static string Wrong(Nodes nodes, int text) => MarksTests.Marked(nodes, text, MarkSource.Spelling);

    // A field, not yet checked.
    private static (Misspellings Misspellings, Nodes Nodes, int Field, TextEditor Editor) AField(string text)
    {
        var shaper = new FakeShaper();
        var sender = new Sender(new CompositorSink());
        var nodes = new Nodes();
        int field = nodes.Add(-1, 0);
        var layout = new TextLayout();
        layout.Layout(shaper, text, new TextStyle { Size = 20 }, 0);
        nodes[field].TextLayout = layout;
        nodes[field].HasSentText = true;
        nodes[field].EndSentLine = layout.LineCount;
        nodes[field].SentTextBox = new Vector4(0, 0, 1000, 20);
        var marks = new Marks(nodes, sender) { Shaper = shaper };
        var documents = new Documents(
            nodes, sender, marks, new Scrollers(nodes, sender),
            new Sections(nodes, sender, new OnScreen(nodes, new())));
        var misspellings = new Misspellings(nodes, marks, documents)
        {
            Checker = new HouseStyle(),
        };
        return (misspellings, nodes, field, new TextEditor(text));
    }

    [Test]
    public async Task AWordIsMarkedOnceTheCaretLeavesIt()
    {
        (Misspellings misspellings, Nodes nodes, int field, TextEditor editor) = AField("our synerg");
        misspellings.Take(field, editor, check: true);
        misspellings.Sync(field, typed: false, force: true);
        editor.MoveTo(10);
        editor.Insert("y");

        misspellings.Sync(field, typed: true, force: true);
        string typing = Wrong(nodes, field);
        bool idle = !misspellings.HasWork(field);
        editor.MoveTo(0);
        bool left = misspellings.HasWork(field);
        misspellings.Sync(field, typed: false, force: false);

        await Assert.That(typing).IsEmpty();
        await Assert.That(idle && left).IsTrue();
        await Assert.That(Wrong(nodes, field)).IsEqualTo("4-11 Squiggle");
        await Assert.That(misspellings.HasWork(field)).IsFalse();
        await Assert.That(misspellings.Changes).IsEqualTo(1);
    }

    [Test]
    public async Task AFieldCheckedNoMoreLosesItsMarks()
    {
        (Misspellings misspellings, Nodes nodes, int field, TextEditor editor) = AField("our synergy");
        misspellings.Take(field, editor, check: true);
        misspellings.Sync(Nothing, typed: false, force: true);
        string marked = Wrong(nodes, field);

        misspellings.Take(field, editor, check: false);
        bool toClear = misspellings.HasWork(Nothing);
        misspellings.Sync(Nothing, typed: false, force: false);

        await Assert.That(marked).IsEqualTo("4-11 Squiggle");
        await Assert.That(toClear).IsTrue();
        await Assert.That(nodes[field].Marks).IsNull();
        await Assert.That(editor.SpellMarks).IsNull();
        await Assert.That(misspellings.HasWork(Nothing)).IsFalse();
    }

    [Test]
    public async Task ADocumentsWordsAreMarkedOnTheirBlocks()
    {
        (Documents documents, Nodes nodes, ScriptState script, int root, Marks marks) =
            DocumentsTests.Of("# fine\n# our synergy");
        var misspellings = new Misspellings(nodes, marks, documents) { Checker = new HouseStyle() };
        misspellings.Take(root, null, check: true);

        misspellings.Sync(Nothing, typed: false, force: true);

        int second = documents.Paragraph(root, 1);
        await Assert.That(Wrong(nodes, documents.Paragraph(root, 0))).IsEmpty();
        await Assert.That(Wrong(nodes, second)).IsEqualTo("6-13 Squiggle");

        List<TextAttributeRun>? runs = misspellings.FoldInto(null, root, script.Length);
        await Assert.That(runs!.Single()).IsEqualTo(new TextAttributeRun(13, 20, RichMark.None, Misspelled: true));
    }

    [Test]
    public async Task EachBlockHasItsOwnWordsAndNoOthers()
    {
        (Documents documents, Nodes nodes, _, int root, Marks marks) =
            DocumentsTests.Of("# synergy\n# fine\n# synergy synergy\n# a synergy");
        var misspellings = new Misspellings(nodes, marks, documents) { Checker = new HouseStyle() };
        misspellings.Take(root, null, check: true);

        misspellings.Sync(Nothing, typed: false, force: true);

        string[] wrong = [.. Enumerable.Range(0, 4).Select(block => Wrong(nodes, documents.Paragraph(root, block)))];
        await Assert.That(string.Join(" | ", wrong))
            .IsEqualTo("2-9 Squiggle |  | 2-9 Squiggle, 10-17 Squiggle | 4-11 Squiggle");
    }
}
