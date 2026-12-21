using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>A document's caret, selection and keys across its blocks, with no tree round them.</summary>
public class DocumentsTests
{
    // A document of a block a line, each character 10 wide and each block 20 tall.
    internal static (Documents Documents, Nodes Nodes, ScriptState Script, int Root, Marks Marks) Of(
        string text,
        ICompositorSink? sink = null)
    {
        var shaper = new FakeShaper();
        var sender = new Sender(sink ?? new CompositorSink());
        var nodes = new Nodes();
        var script = new ScriptState();
        script.Insert(text);
        int root = nodes.Add(-1, 0);
        nodes[root].Part = DocumentPart.Document;
        int before = -1;
        for (int block = 0; block < script.BlockCount; block++)
        {
            int paragraph = nodes.Add(root, block + 1);
            string line = script.Text[script.BlockStart(block)..script.BlockEnd(block)].ToString();
            var layout = new TextLayout();
            layout.Layout(shaper, line, new TextStyle { Size = 20 }, 0);
            ref Node node = ref nodes[paragraph];
            node.Part = DocumentPart.Block;
            node.OptionIndex = block;
            node.TextLayout = layout;
            node.HasSentText = true;
            node.EndSentLine = layout.LineCount;
            node.SentRect = new RectF(0, block * 20, 1000, 20);
            node.SentTextBox = new Vector4(0, 0, 1000, 20);
            if (before < 0)
            {
                nodes[root].FirstChild = paragraph;
            }
            else
            {
                nodes[before].NextSibling = paragraph;
            }

            before = paragraph;
        }

        var marks = new Marks(nodes, sender) { Shaper = shaper };
        var documents = new Documents(
            nodes, sender, marks, new Scrollers(nodes, sender),
            new Sections(nodes, sender, new OnScreen(nodes, new())));
        documents.Take(root, script, script.ShapeVersion);
        return (documents, nodes, script, root, marks);
    }

    private static PlatformEvent Key(int key, KeyModifiers modifiers = KeyModifiers.None) =>
        new() { Kind = PlatformEventKind.KeyDown, Key = key, Modifiers = modifiers };

    [Test]
    public async Task APressAndADragSelectAcrossBlocks()
    {
        (Documents documents, _, ScriptState script, int root, Marks marks) = Of("one\ntwo");

        DocumentNews press = documents.Press(root, 11, 10, 1, KeyModifiers.None, null);
        bool held = documents.Drag(21, 30, null, focused: true, out DocumentNews drag);

        await Assert.That(press).IsEqualTo(DocumentNews.Changed);
        await Assert.That(held && drag == DocumentNews.Changed).IsTrue();
        await Assert.That((script.Anchor, script.Caret)).IsEqualTo((1, 6));
        int first = documents.Paragraph(root, 0);
        int second = documents.Paragraph(root, 1);
        await Assert.That(marks.SelectionOf(first)).IsEqualTo((1, 3));
        await Assert.That(marks.SelectionOf(second)).IsEqualTo((0, 2));

        documents.Blurred(root);

        await Assert.That(marks.SelectionOf(first)).IsEqualTo((0, 0));
        await Assert.That(documents.Dragged).IsEqualTo(-1);
    }

    [Test]
    public async Task DownKeepsItsPlaceAcrossAShortBlock()
    {
        (Documents documents, _, ScriptState script, int root, _) = Of("long one\nab\nlong two");
        documents.MoveCaret(root, 6);

        PlatformEvent down = Key(Keys.Down);
        documents.Key(root, in down, null);
        int inShort = script.Caret;
        documents.Key(root, in down, null);

        await Assert.That(inShort).IsEqualTo(script.BlockEnd(1));
        await Assert.That(script.Caret).IsEqualTo(script.BlockStart(2) + 6);
    }

    [Test]
    public async Task AKeySaysWhatCameOfIt()
    {
        (Documents documents, _, ScriptState script, int root, _) = Of("one");

        PlatformEvent escape = Key(Keys.Escape);
        PlatformEvent tab = Key(Keys.Tab);
        PlatformEvent backspace = Key(Keys.Backspace);

        await Assert.That(documents.Key(root, in escape, null).News).IsEqualTo(DocumentNews.Left);
        DocumentAnswer left = documents.Key(root, in tab, null);
        await Assert.That(left).IsEqualTo(new DocumentAnswer(EditResult.None, DocumentNews.None));
        DocumentAnswer edit = documents.Key(root, in backspace, null);
        await Assert.That(edit).IsEqualTo(new DocumentAnswer(EditResult.TextChanged, DocumentNews.Changed));
        await Assert.That(script.Text.ToString()).IsEqualTo("on");
        await Assert.That(documents.IsCurrent(root)).IsFalse();
    }

    [Test]
    public async Task ADocumentThatLostBlocksForgetsWhereTheyWere()
    {
        (Documents documents, _, ScriptState script, int root, _) = Of("one\ntwo");
        int before = documents.Paragraphs(root).Length;
        script.SelectAll();
        script.Insert("x");

        documents.Take(root, script, script.ShapeVersion);
        documents.Sync(root, focused: true);

        await Assert.That(before).IsEqualTo(2);
        await Assert.That(documents.Paragraphs(root).Length).IsEqualTo(1);
    }
}
