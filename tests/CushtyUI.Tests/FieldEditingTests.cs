using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI.Tests;

/// <summary>A text field's caret, selection and keys, with no tree round it.</summary>
public class FieldEditingTests
{
    private sealed class Sent : ICompositorSink
    {
        public readonly List<CompositorCommand> Commands = [];

        public void Send(in CompositorCommand command) => Commands.Add(command);

        public void SendGlyphs(int visual, ReadOnlySpan<PlacedGlyph> glyphs) { }

        public int Reveals => Commands.Count(command => command.Kind == CommandKind.ScrollIntoView);
    }

    // A field with the focus, each character 10 wide and each line 20 tall.
    private sealed class AField
    {
        public readonly Sent Sent = new();
        public readonly Nodes Nodes = new();
        public readonly Fields Fields;
        public readonly TextEditor Editor;
        public readonly int Index;

        public AField(string text, bool multiline = false, bool masked = false, bool escapeClears = false)
        {
            var shaper = new FakeShaper();
            var sender = new Sender(Sent);
            var marks = new Marks(Nodes, sender) { Shaper = shaper };
            Fields = new Fields(Nodes, sender, marks, new Scrollers(Nodes, sender));
            Editor = new TextEditor(text) { Multiline = multiline };
            Index = Nodes.Add(-1, 0);
            var layout = new TextLayout();
            layout.Layout(shaper, text, new TextStyle { Size = 20 }, 0);
            ref Node node = ref Nodes[Index];
            node.TextLayout = layout;
            node.Rect = node.SentRect = new RectF(0, 0, 100, layout.LineCount * 20);
            var described = new FieldDesc { Editor = Editor, Masked = masked, EscapeClears = escapeClears };
            Fields.Take(Index, in described, readOnly: false);
        }

        public (EditResult Result, bool Leaves) Key(
            int key,
            KeyModifiers modifiers = KeyModifiers.None,
            bool bound = false)
        {
            var input = new PlatformEvent { Kind = PlatformEventKind.KeyDown, Key = key, Modifiers = modifiers };
            EditResult result = Fields.Key(Index, in input, null, bound, out bool leaves);
            return (result, leaves);
        }
    }

    [Test]
    public async Task APressAndADragSelect()
    {
        var field = new AField("one two");

        field.Fields.Press(field.Index, 11, 5, 1, KeyModifiers.None, null);
        int dragged = field.Fields.Dragged;
        field.Fields.Drag(41, 5, null);
        (int, int) selected = (field.Editor.Anchor, field.Editor.Caret);
        field.Fields.Release();

        await Assert.That(dragged).IsEqualTo(field.Index);
        await Assert.That(selected).IsEqualTo((1, 4));
        await Assert.That(field.Fields.Drag(0, 5, null)).IsFalse();
    }

    [Test]
    public async Task ATripleClicksDragTakesWholeLines()
    {
        var field = new AField("one\ntwo\nthree", multiline: true);

        field.Fields.Press(field.Index, 11, 25, 3, KeyModifiers.None, null);
        (int, int) line = (field.Editor.SelectionStart, field.Editor.SelectionEnd);
        field.Fields.Drag(11, 45, null);
        (int, int) down = (field.Editor.SelectionStart, field.Editor.SelectionEnd);
        field.Fields.Drag(11, 5, null);
        (int, int) up = (field.Editor.SelectionStart, field.Editor.SelectionEnd);

        await Assert.That(line).IsEqualTo((4, 8));
        await Assert.That(down).IsEqualTo((4, 13));
        await Assert.That(up).IsEqualTo((0, 8));
    }

    [Test]
    public async Task DownKeepsItsPlaceAcrossAShortLine()
    {
        var field = new AField("long one\nab\nlong two", multiline: true);
        field.Fields.MoveCaret(field.Index, 6);

        field.Key(Keys.Down);
        int inShort = field.Editor.Caret;
        field.Key(Keys.Down);

        await Assert.That(inShort).IsEqualTo(11);
        await Assert.That(field.Editor.Caret).IsEqualTo(18);
    }

    [Test]
    public async Task AKeySaysWhatCameOfIt()
    {
        var search = new AField("one", escapeClears: true);

        await Assert.That(search.Key(Keys.Up, bound: true)).IsEqualTo((EditResult.None, false));
        await Assert.That(search.Key(Keys.Escape, bound: true)).IsEqualTo((EditResult.None, false));
        await Assert.That(search.Key(Keys.Left)).IsEqualTo((EditResult.Handled, false));
        await Assert.That(search.Key(Keys.Escape)).IsEqualTo((EditResult.TextChanged, false));
        await Assert.That(search.Editor.Text.Length).IsEqualTo(0);
        await Assert.That(search.Key(Keys.Escape)).IsEqualTo((EditResult.None, true));
        await Assert.That(search.Key('s')).IsEqualTo((EditResult.Handled, false));
        await Assert.That(search.Key('s', KeyModifiers.Ctrl)).IsEqualTo((EditResult.None, false));
        await Assert.That(search.Key('f', KeyModifiers.Alt)).IsEqualTo((EditResult.None, false)); // opens a menu
    }

    [Test]
    public async Task APasswordGivesNothingAwayByItsWords()
    {
        var field = new AField("one two", masked: true);
        field.Fields.Press(field.Index, 11, 5, 2, KeyModifiers.None, null);
        (int, int) selected = (field.Editor.SelectionStart, field.Editor.SelectionEnd);
        field.Key('x', KeyModifiers.Ctrl);
        int left = field.Editor.Text.Length;
        field.Fields.MoveCaret(field.Index, 1);

        field.Key(Keys.Right, KeyModifiers.Ctrl);

        await Assert.That(selected).IsEqualTo((0, 7));
        await Assert.That(left).IsEqualTo(7);
        await Assert.That(field.Editor.Caret).IsEqualTo(7);
    }

    [Test]
    public async Task ALongLineScrollsToItsCaretAndBack()
    {
        var field = new AField("a line of thirty characters or");

        field.Fields.FollowCaret(field.Index, 1); // the caret starts at the end
        float end = field.Nodes[field.Index].Field!.ScrollX;
        int at = field.Fields.IndexAt(field.Index, 1, 5, null);
        field.Fields.MoveCaret(field.Index, 0);
        field.Fields.FollowCaret(field.Index, 1);

        await Assert.That(end).IsEqualTo(201f); // 300 wide in 100, and the caret's own pixel
        await Assert.That(at).IsEqualTo(20);
        await Assert.That(field.Nodes[field.Index].Field!.ScrollX).IsEqualTo(0f);
    }

    [Test]
    public async Task TheCaretIsSentWhenItMovesAndGoesWithTheFocus()
    {
        var field = new AField("one\ntwo", multiline: true);
        field.Nodes[field.Index].Layout.Scroll = ScrollMode.Vertical;

        field.Fields.ShowCaret(field.Index, reveal: true);
        int reveals = field.Sent.Reveals;
        bool shown = field.Fields.InputArea(field.Index, null, out RectF area, out float caretX);
        field.Sent.Commands.Clear();
        field.Fields.ShowCaret(field.Index, reveal: true);
        int again = field.Sent.Commands.Count;
        field.Fields.MoveCaret(field.Index, 0);
        field.Fields.ShowCaret(field.Index, reveal: false);
        int held = field.Sent.Reveals;
        field.Fields.Blurred(field.Index);

        await Assert.That((reveals, again, held)).IsEqualTo((1, 0, 0));
        await Assert.That(shown).IsTrue();
        await Assert.That((area.Y, caretX)).IsEqualTo((20f, 30f));
        await Assert.That(field.Fields.InputArea(field.Index, null, out _, out _)).IsFalse();
        await Assert.That(field.Sent.Commands[^1].Value).IsEqualTo(Vector4.Zero);
    }

    [Test]
    public async Task AFieldThatWentLeavesNothingForTheNext()
    {
        var field = new AField("a line of thirty characters or");
        field.Fields.FollowCaret(field.Index, 1);
        field.Fields.ShowCaret(field.Index, reveal: true);
        field.Fields.Press(field.Index, 11, 5, 1, KeyModifiers.None, null);
        Field before = field.Nodes[field.Index].Field!;

        field.Fields.Drop(field.Index);
        int dragged = field.Fields.Dragged;
        var other = new FieldDesc { Editor = new TextEditor("x") };
        field.Fields.Take(field.Index, in other, readOnly: true);

        Field after = field.Nodes[field.Index].Field!;
        await Assert.That(dragged).IsEqualTo(-1);
        await Assert.That(after).IsSameReferenceAs(before); // made ready once, so a list of fields scrolls for nothing
        await Assert.That((after.ScrollX, after.Sent.Shown, after.Masked)).IsEqualTo((0f, false, false));
        await Assert.That(after.Editor.ReadOnly).IsTrue();
    }
}
