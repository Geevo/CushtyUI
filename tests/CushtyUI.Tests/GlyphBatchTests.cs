using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Hosting;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// What a new page sends: its glyphs three to a command, and of its paint only what a new visual hasn't got.
public class GlyphBatchTests
{
    private sealed class WordsApp : App<SubMsg>
    {
        protected override void Render()
        {
            Root.Fill(Colors.Background).Pad(20);
            Text("Seventeen glyphs!");
            Text("Two lines of it,\nthe second longer");
        }

        protected override void Update(UiContext ui, SubMsg message) { }
    }

    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    public async Task ACommandGivesBackTheGlyphsPutInIt(int count)
    {
        uint[] ids = [7, 0xFFFF_FFFF, 0x7FA0_0001]; // the last two would be NaNs, read as numbers
        LayoutGlyph[] glyphs =
            [.. ids.Take(count).Select((id, place) => new LayoutGlyph { Glyph = id, X = place * 10, Y = 8 })];
        CompositorCommand command = CompositorCommand.Glyphs(5, glyphs, x: 100, y: 4.5f);

        await Assert.That((int)command.GlyphCount).IsEqualTo(count);
        await Assert.That(command.Value.W).IsEqualTo(12.5f);
        for (int i = 0; i < count; i++)
        {
            await Assert.That(command.GlyphAt(i)).IsEqualTo(ids[i]);
            await Assert.That(command.Value[i]).IsEqualTo(100f + (i * 10));
        }
    }

    // Seven glyphs of one line and two of the next are three commands and one: a command's glyphs share a baseline.
    // A run in another order (a paragraph's span) goes in that order.
    [Test]
    public async Task GlyphsGoThreeToACommandAndNeverTwoLinesInOne()
    {
        const int Lines = 7;
        LayoutGlyph[] glyphs =
        [
            .. Enumerable.Range(0, 9)
                .Select(place => new LayoutGlyph { Glyph = 1, X = place, Y = place < Lines ? 10 : 20 }),
        ];
        int[] backwards = [.. Enumerable.Range(0, glyphs.Length).Reverse()];
        var sink = new RecordingSink();
        var sender = new Sender(sink);
        sender.Send(CompositorCommand.Create(1, 0));
        sender.Send(CompositorCommand.Text(1, glyphs.Length, 0, 12, 0));
        sender.Glyphs(1, glyphs, 100, 0);
        await Assert.That(sink.Count(CommandKind.TextGlyphs)).IsEqualTo(4);
        await Assert.That(sink.Compositor.GetGlyphAt(1, 8)).IsEqualTo(new Vector2(108, 20));

        sender.Send(CompositorCommand.Text(1, glyphs.Length, 0, 12, 0));
        sender.Glyphs(1, glyphs, backwards, 100, 0);
        await Assert.That(sink.Count(CommandKind.TextGlyphs)).IsEqualTo(8);
        await Assert.That(sink.Compositor.GetGlyphAt(1, 0)).IsEqualTo(new Vector2(108, 20));
        await Assert.That(sink.Compositor.GetGlyphAt(1, 8)).IsEqualTo(new Vector2(100, 10));
    }

    // The compositor remembers where the last glyphs' visual is: one moved up by another's removal, or made again after
    // its own, still gets its glyphs, and one that's gone gets none.
    [Test]
    public async Task GlyphsFindTheirVisualAfterItMovesOrGoes()
    {
        var compositor = new Compositor();
        var scene = new CushtyUI.Scene.Scene();
        void Write(int visual, float x)
        {
            compositor.Apply(CompositorCommand.Text(visual, 1, 0, 12, 0));
            compositor.Apply(CompositorCommand.Glyphs(visual, [new LayoutGlyph { Glyph = 1, X = x }], 0, 0));
        }

        for (int visual = 1; visual <= 3; visual++)
        {
            compositor.Apply(CompositorCommand.Create(visual, 0));
            Write(visual, visual);
        }

        compositor.Apply(CompositorCommand.Remove(1, 0));
        compositor.BuildScene(scene, 0); // closes the hole it left
        Write(3, 30);
        Write(2, 20);
        compositor.Apply(CompositorCommand.Remove(2, 0));
        compositor.Apply(CompositorCommand.Glyphs(2, [new LayoutGlyph { Glyph = 1, X = 99 }], 0, 0));
        compositor.Apply(CompositorCommand.Create(2, 0));
        Write(2, 21);

        await Assert.That(compositor.GetGlyphAt(3, 0).X).IsEqualTo(30f);
        await Assert.That(compositor.GetGlyphAt(2, 0).X).IsEqualTo(21f);
    }

    // Reduced motion takes the spring off every command on its way, and a glyph kept there went with it.
    [Test]
    public async Task TextIsTheSameWithReducedMotion()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        byte[] Pixels(bool reduced)
        {
            using var host = new HeadlessHost(new WordsApp { ReducedMotion = reduced },
                new HeadlessOptions { Width = 300, Height = 120, Fonts = fonts });
            host.Settle();
            return [.. host.Capture().Pixels];
        }

        byte[] moving = Pixels(false);
        await Assert.That(moving.Distinct().Count()).IsGreaterThan(2);
        await Assert.That(Pixels(true).SequenceEqual(moving)).IsTrue();
    }

    [Test]
    public async Task ANewElementSendsOnlyThePaintItHas()
    {
        var sink = new RecordingSink();
        var tree = new ElementTree<SubMsg>(sink) { Motion = MotionMode.Off };
        var ui = new Ui<SubMsg>();
        ui.Reset(200, 200);
        ui.Box().Id(1).Height(20);
        tree.Update(ui, 0);
        int plain = sink.Count(CommandKind.SetProperty);

        sink.Reset();
        ui.Reset(200, 200);
        ui.Box().Id(1).Height(20);
        ui.Box().Id(2).Height(20);
        tree.Update(ui, 0);
        await Assert.That(sink.Count(CommandKind.SetProperty)).IsEqualTo(1); // its bounds
        await Assert.That(plain).IsGreaterThan(0);

        sink.Reset();
        ui.Reset(200, 200);
        ui.Box().Id(1).Height(20);
        ui.Box().Id(2).Height(20);
        ui.Box().Id(3).Height(20).Fill(new ColorF(1, 0, 0)).Opacity(0.5f);
        tree.Update(ui, 0);
        await Assert.That(sink.Count(CommandKind.SetProperty)).IsEqualTo(3);
    }
}
