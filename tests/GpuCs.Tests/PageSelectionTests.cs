using GpuCs.Compositing;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>A selection across a page's texts, with no tree round them.</summary>
public class PageSelectionTests
{
    // A Selectable() element of a text a row, each character 10 wide and each row 20 tall.
    private sealed class Reader
    {
        public readonly Nodes Nodes = new();
        public readonly Marks Marks;
        public readonly PageSelection Selection;
        public readonly int Root;

        public Reader(params string[] rows)
        {
            Marks = new Marks(Nodes, new Sender(new CompositorSink())) { Shaper = new FakeShaper() };
            Selection = new PageSelection(Nodes, Marks);
            Root = Nodes.Add(-1, 0);
            Nodes[Root].Selectable = true;
            int before = -1;
            for (int row = 0; row < rows.Length; row++)
            {
                int text = Add(row, rows[row]);
                if (before < 0)
                {
                    Nodes[Root].FirstChild = text;
                }
                else
                {
                    Nodes[before].NextSibling = text;
                }

                before = text;
            }
        }

        public int Add(int row, string text)
        {
            var layout = new TextLayout();
            layout.Layout(new FakeShaper(), text, new TextStyle { Size = 20 }, 0);
            int index = Nodes.Add(Root, row + 1);
            ref Node node = ref Nodes[index];
            node.HasText = node.HasSentText = node.HasSentRect = true;
            node.TextLayout = layout;
            node.EndSentLine = layout.LineCount;
            node.Rect = node.SentRect = new RectF(0, row * 20, 1000, 20);
            return index;
        }

        public int Row(int row) => Nodes.Find(Root, row + 1);

        public string Copied()
        {
            char[] buffer = [];
            int length = Selection.Copy(ref buffer);
            return new string(buffer, 0, length);
        }
    }

    [Test]
    public async Task ADragSelectsAcrossTexts()
    {
        var reader = new Reader("one", "two", "three");

        bool pressed = reader.Selection.Press(reader.Root, 11, 10, 1, extend: false, null);
        bool empty = !reader.Selection.HasText;
        reader.Selection.Drag(21, 50, null);

        await Assert.That(pressed && empty).IsTrue();
        await Assert.That(reader.Copied()).IsEqualTo("ne\ntwo\nth");
        await Assert.That(reader.Marks.SelectionOf(reader.Row(0))).IsEqualTo((1, 3));
        await Assert.That(reader.Marks.SelectionOf(reader.Row(1))).IsEqualTo((0, 3));
        await Assert.That(reader.Marks.SelectionOf(reader.Row(2))).IsEqualTo((0, 2));

        reader.Selection.Drag(21, 10, null);

        await Assert.That(reader.Copied()).IsEqualTo("n");
        await Assert.That(reader.Marks.SelectionOf(reader.Row(2))).IsEqualTo((0, 0));
        await Assert.That(reader.Selection.Release(null)).IsTrue();
        await Assert.That(reader.Selection.Release(null)).IsFalse();
    }

    [Test]
    public async Task ADoubleClickDraggedBackKeepsItsWord()
    {
        var reader = new Reader("one two", "three four");
        reader.Selection.Press(reader.Root, 71, 30, 2, extend: false, null);
        string word = reader.Copied();

        reader.Selection.Drag(51, 10, null);

        await Assert.That(word).IsEqualTo("four");
        await Assert.That(reader.Copied()).IsEqualTo("two\nthree four");
        await Assert.That(reader.Selection.FocusIsFirstIn(reader.Row(0), 4)).IsTrue();
    }

    [Test]
    public async Task DownKeepsItsPlaceAcrossAShortTextAndOtherKeys()
    {
        var reader = new Reader("long one", "ab", "long two");
        reader.Selection.Press(reader.Root, 61, 10, 1, extend: false, null);

        reader.Selection.Extend(Keys.Down, byWord: false);
        (int Node, int Index) inShort = reader.Selection.Focus;
        bool other = reader.Selection.Extend('x', byWord: false);
        reader.Selection.Extend(Keys.Down, byWord: false);

        await Assert.That(inShort).IsEqualTo((reader.Row(1), 2));
        await Assert.That(other).IsFalse();
        await Assert.That(reader.Selection.Focus).IsEqualTo((reader.Row(2), 6));
    }

    [Test]
    public async Task ATextThatLeavesAndComesBackIsSelectedAgain()
    {
        var reader = new Reader("one", "two", "three");
        reader.Selection.Press(reader.Root, 11, 10, 1, extend: false, null);
        reader.Selection.Drag(21, 50, null);
        int first = reader.Row(0);
        int second = reader.Row(1);

        reader.Selection.Leave(first);
        reader.Nodes.Remove(first);
        reader.Nodes[reader.Root].FirstChild = second;
        reader.Selection.Refresh();
        string away = reader.Copied();
        int back = reader.Add(0, "one");
        reader.Nodes[back].NextSibling = second;
        reader.Nodes[reader.Root].FirstChild = back;
        reader.Selection.Refresh();

        await Assert.That(away).IsEqualTo("two\nth");
        await Assert.That(reader.Copied()).IsEqualTo("ne\ntwo\nth");

        reader.Nodes[reader.Root].Selectable = false;
        reader.Selection.Refresh();

        await Assert.That(reader.Selection.HasText).IsFalse();
        await Assert.That(reader.Marks.SelectionOf(second)).IsEqualTo((0, 0));
    }

    [Test]
    public async Task HtmlEscapesWhatItWouldReadAsItsOwn()
    {
        var reader = new Reader("a<b & c", "d");

        bool selected = reader.Selection.SelectAll(reader.Root);

        await Assert.That(selected).IsTrue();
        await Assert.That(reader.Selection.Html()).IsEqualTo("<p>a&lt;b &amp; c</p><p>d</p>");
        await Assert.That(new Reader().Selection.SelectAll(0)).IsFalse();
    }
}
