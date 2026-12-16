using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>A text field's colours, line numbers and the lines it sends, with no tree round it.</summary>
public class FieldDrawingTests
{
    private static readonly ColorF Red = new(1, 0, 0, 1);

    private sealed class Sent : ICompositorSink
    {
        public readonly List<CompositorCommand> Commands = [];

        public void Send(in CompositorCommand command) => Commands.Add(command);

        public int Glyphs => Commands.Count(command => command.Kind == CommandKind.TextGlyph);

        public int Colored => Commands.Count(command => command.Kind == CommandKind.TextGlyph && command.Value.W > 0);

        public float Held => Commands.Last(command => command.Property == VisualProperty.PinnedGlyphs).Value.X;
    }

    // A field whose text is laid out, each line 20 tall.
    private sealed class AField
    {
        public readonly Sent Sent = new();
        public readonly Nodes Nodes = new();
        public readonly Fields Fields;
        public readonly FieldDrawing Drawing;
        public readonly int Index;
        public FieldDesc Described;
        public (float Top, float Bottom) Shown = (0, 100);
        private readonly FakeShaper _shaper = new();
        private readonly TextLayout _layout = new();
        private LayoutGlyph[] _placed = new LayoutGlyph[16];
        private int[]? _lineEnds = new int[16];

        public AField(string text)
        {
            var sender = new Sender(Sent);
            var marks = new Marks(Nodes, sender) { Shaper = _shaper };
            Fields = new Fields(Nodes, sender, marks, new Scrollers(Nodes, sender));
            Drawing = new FieldDrawing(Nodes, sender, Fields, _ => Shown);
            Index = Nodes.Add(-1, 0);
            Described = new FieldDesc { Editor = new TextEditor(text) { Multiline = true } };
            Fields.Take(Index, in Described, readOnly: false);
            _layout.Layout(_shaper, text, new TextStyle { Size = 20 }, 0);
        }

        public bool HasChanged => Drawing.HasChanged(Index, _layout);

        public DrawnField? Drawn => Nodes[Index].Drawn;

        public bool Take(params ColorF[] inks)
        {
            Drawing.TakeNumbers(Index, in Described, _shaper, default, 20);
            return Drawing.Take(Index, in Described, inks, Theme.Light);
        }

        public void Send()
        {
            Sent.Commands.Clear();
            var box = new Vector4(50, 0, 1000, 1000);
            int count = _layout.Place(_shaper, box.Z, box.W, ref _placed, ref _lineEnds);
            Drawing.Send(Index, _layout, _placed.AsSpan(0, count), _lineEnds, box, _shaper, Theme.Light);
        }
    }

    [Test]
    public async Task APlainFieldKeepsNothing()
    {
        var field = new AField("one");

        bool changed = field.Take();
        field.Send();

        await Assert.That(changed).IsFalse();
        await Assert.That(field.Drawn).IsNull();
        await Assert.That((field.Sent.Glyphs, field.Sent.Colored)).IsEqualTo((3, 0));
    }

    [Test]
    public async Task ItsColoursAreSentAgainOnlyWhenTheyChange()
    {
        var field = new AField("one two");
        field.Described.ColorRuns = [new StyledRun(0, 3, 0)];

        bool first = field.Take(Red);
        bool waiting = field.HasChanged;
        field.Send();
        int colored = field.Sent.Colored;
        bool same = field.Take(Red);
        bool sent = field.HasChanged;
        field.Described.ColorRuns = null;
        bool gone = field.Take();
        field.Send();

        await Assert.That((first, waiting, same, sent, gone)).IsEqualTo((true, true, false, false, true));
        await Assert.That((colored, field.Sent.Colored)).IsEqualTo((3, 0));
    }

    [Test]
    public async Task TheNumberOfTheCaretsLineChangesWithIt()
    {
        var field = new AField("one\ntwo");
        field.Described.LineNumbers = true;
        field.Take();

        field.Send();
        float held = field.Sent.Held;
        int numbers = field.Sent.Colored;
        bool before = field.HasChanged;
        field.Fields.MoveCaret(field.Index, 5);
        bool sameLine = field.HasChanged;
        field.Fields.MoveCaret(field.Index, 1);

        await Assert.That((held, numbers)).IsEqualTo((2f, 2));
        await Assert.That((before, sameLine, field.HasChanged)).IsEqualTo((false, false, true));
    }

    [Test]
    public async Task ALongFieldSendsTheLinesNearTheViewAndAgainPastThem()
    {
        var field = new AField(string.Join('\n', Enumerable.Repeat("twenty letters a line", 1000)));
        field.Take();

        field.Send();
        Node sent = field.Nodes[field.Index];
        int near = field.Drawing.ScrolledPast().Count;
        field.Shown = (5000, 5100);
        int past = field.Drawing.ScrolledPast().Count;
        int told = field.Drawing.ScrolledPast().Count;
        bool stale = field.Drawing.Stale;
        field.Send();

        await Assert.That(sent.FirstSentLine).IsEqualTo(0);
        await Assert.That(sent.EndSentLine).IsLessThan(50);
        await Assert.That((near, past, told)).IsEqualTo((0, 1, 0));
        await Assert.That((stale, field.Drawing.Stale)).IsEqualTo((true, false));
        await Assert.That(field.Nodes[field.Index].FirstSentLine).IsGreaterThan(200);
        field.Drawing.Drop(field.Index);
        await Assert.That(field.Drawing.ScrolledPast()).IsEmpty();
    }

    [Test]
    public async Task AnElementThatIsNoFieldAnyMoreIsSentWithoutItsNumbers()
    {
        var field = new AField("one");
        field.Described.LineNumbers = true;
        field.Take();
        field.Send();
        field.Nodes[field.Index].HasSentText = true;
        field.Described = default;

        bool changed = field.Take();

        await Assert.That(changed).IsTrue();
        await Assert.That(field.Sent.Held).IsEqualTo(0f);
        await Assert.That(field.Drawn).IsNull();
        await Assert.That(field.Nodes[field.Index].HasSentText).IsFalse();
    }
}
