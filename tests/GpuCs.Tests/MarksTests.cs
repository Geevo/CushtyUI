using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>What is marked on a text, with no tree: ranges go in and rectangles come out.</summary>
public class MarksTests
{
    // Every character is 10 wide, and a line 20 tall.
    private static readonly TextStyle Style = new() { Size = 20, Wrap = true };

    private sealed class Sent : ICompositorSink
    {
        public readonly List<CompositorCommand> Commands = [];

        public void Send(in CompositorCommand command) => Commands.Add(command);

        public RectF[] Rects(CommandKind kind) =>
            [.. Commands.Where(command => command.Kind == kind)
                .Select(command => new RectF(command.Value.X, command.Value.Y, command.Value.Z, command.Value.W))];
    }

    private static (Marks Marks, Nodes Nodes, int Text, Sent Sent) AText(string text, float width = 1000)
    {
        var shaper = new FakeShaper();
        var sent = new Sent();
        var nodes = new Nodes();
        int index = nodes.Add(-1, 0);
        var layout = new TextLayout();
        layout.Layout(shaper, text, Style, width);
        nodes[index].TextLayout = layout;
        nodes[index].HasSentText = true;
        nodes[index].EndSentLine = layout.LineCount;
        nodes[index].SentTextBox = new Vector4(0, 0, width, layout.LineCount * 20);
        return (new Marks(nodes, new Sender(sent)) { Shaper = shaper }, nodes, index, sent);
    }

    /// <summary>What one source marks on a text, as "3-5 Match, 8-10 Match".</summary>
    internal static string Marked(Nodes nodes, int text, MarkSource source)
    {
        List<MarkRange> ranges = nodes[text].Marks?.BySource[(int)source] ?? [];
        return string.Join(", ", ranges.Select(range => $"{range.Start}-{range.End} {range.Look}"));
    }

    [Test]
    public async Task ARangeIsDrawnBehindItsLettersOnEachLine()
    {
        (Marks marks, _, int text, Sent sent) = AText("one two", width: 45);

        marks.Select(text, 1, 6, runsOn: false);

        RectF[] rects = sent.Rects(CommandKind.SelectRect);
        await Assert.That(rects.Any(rect => rect.X == 10 && rect.Y == 0)).IsTrue();
        await Assert.That(rects.Any(rect => rect.X == 0 && rect.Y == 20 && rect.Width == 20)).IsTrue();
        await Assert.That(marks.SelectionOf(text)).IsEqualTo((1, 6));
        await Assert.That(marks.SelectionChanges).IsEqualTo(1);
    }

    [Test]
    public async Task EachSourceReplacesOnlyItsOwn()
    {
        (Marks marks, _, int text, Sent sent) = AText("one two");
        marks.Add(new MarkRange(0, 3, MarkLook.Squiggle));
        marks.Set(text, MarkSource.Spelling);
        marks.Add(new MarkRange(4, 7, MarkLook.CurrentMatch));
        marks.Set(text, MarkSource.Find);
        marks.Set(text, MarkSource.Spelling);

        marks.Send(text);

        await Assert.That(sent.Rects(CommandKind.SpellRect)).IsEmpty();
        // the match a find is on is drawn twice over
        await Assert.That(sent.Rects(CommandKind.MatchRect).Length).IsEqualTo(2);
        await Assert.That(sent.Commands[0].Value.X).IsEqualTo(2);
    }

    [Test]
    public async Task TheSameRangesAgainAreNoChange()
    {
        (Marks marks, _, int text, Sent sent) = AText("one two");
        marks.Add(new MarkRange(0, 3, MarkLook.Match));
        bool first = marks.Set(text, MarkSource.Find);
        marks.Add(new MarkRange(0, 3, MarkLook.Match));
        bool again = marks.Set(text, MarkSource.Find);
        marks.Select(text, 0, 2, runsOn: false);
        int commands = sent.Commands.Count;
        marks.Select(text, 0, 2, runsOn: false);

        await Assert.That(first).IsTrue();
        await Assert.That(again).IsFalse();
        await Assert.That(sent.Commands.Count).IsEqualTo(commands);
    }

    [Test]
    public async Task MarksThatGoAreTakenOffTheScreenAndKeptByNothing()
    {
        (Marks marks, Nodes nodes, int text, Sent sent) = AText("one two");
        marks.Select(text, 0, 2, runsOn: false);
        sent.Commands.Clear();

        marks.Select(text, 0, 0, runsOn: false);

        await Assert.That(sent.Commands.Single().Kind).IsEqualTo(CommandKind.SetRects);
        await Assert.That(sent.Commands[0].Value.X).IsEqualTo(0);
        await Assert.That(nodes[text].Marks == null).IsTrue();
    }

    [Test]
    public async Task WhatWasKeptForMoreMarksGoesWithATrim()
    {
        (Marks marks, Nodes nodes, int text, _) = AText("one two");
        marks.Select(text, 0, 2, runsOn: false);
        MarkSet first = nodes[text].Marks!;
        marks.Select(text, 0, 0, runsOn: false);
        marks.Select(text, 0, 3, runsOn: false);
        MarkSet again = nodes[text].Marks!;
        marks.Select(text, 0, 0, runsOn: false);

        marks.Trim();
        marks.Select(text, 0, 2, runsOn: false);

        await Assert.That(ReferenceEquals(first, again)).IsTrue();
        await Assert.That(ReferenceEquals(first, nodes[text].Marks)).IsFalse();
    }

    [Test]
    public async Task ARangeMakesRoomForWhatIsComposedAtTheCaret()
    {
        (Marks marks, Nodes nodes, int text, _) = AText("one__ two");

        marks.Add(new MarkRange(0, 3, MarkLook.Match), caret: 3, composing: 2); // ends at the caret
        marks.Add(new MarkRange(3, 7, MarkLook.Match), caret: 3, composing: 2); // starts there
        marks.Set(text, MarkSource.Find);

        string ranges = Marked(nodes, text, MarkSource.Find);
        await Assert.That(ranges).IsEqualTo("0-3 Match, 5-9 Match");
    }

    [Test]
    public async Task OnlyTheLinesSentAreMarked()
    {
        (Marks marks, Nodes nodes, int text, Sent sent) = AText("a\nb\nc\nd");
        (nodes[text].FirstSentLine, nodes[text].EndSentLine) = (1, 3);

        marks.Add(new MarkRange(0, 7, MarkLook.Match));
        marks.Set(text, MarkSource.Find);
        marks.Send(text);

        string tops = string.Join(' ', sent.Rects(CommandKind.MatchRect).Select(rect => rect.Y));
        await Assert.That(tops).IsEqualTo("20 40");
    }
}
