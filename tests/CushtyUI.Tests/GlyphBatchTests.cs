using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Hosting;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// What a new page sends: a text's glyphs in one piece, and of its paint only what a new visual hasn't got.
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

    private static PlacedGlyph[] Glyphs(int first, int count) =>
        [.. Enumerable.Range(first, count).Select(id => new PlacedGlyph { Glyph = (uint)id, X = id, Y = 1 })];

    // The ring holds 8 glyphs: runs of 5 go round its end, and each comes out as it went in.
    [Test]
    public async Task GlyphsComeOutOfTheQueueAsTheyWentIn()
    {
        using var queue = new CommandQueue(4);
        var taken = new List<uint>();
        for (int run = 0; run < 5; run++)
        {
            queue.EnqueueGlyphs(run, Glyphs(run * 5, 5));
            queue.Commit();
            while (queue.TryDequeue(out CompositorCommand command))
            {
                foreach (PlacedGlyph glyph in queue.GlyphsOf(in command))
                {
                    taken.Add(glyph.Glyph);
                }
            }
        }

        await Assert.That(taken.SequenceEqual(Enumerable.Range(0, 25).Select(id => (uint)id))).IsTrue();
    }

    // One thread sending and reading (headless) can't wait for itself: the glyphs' ring grows, as the commands' does.
    [Test]
    public async Task ALongTextGrowsTheQueueOfOneThread()
    {
        const int Long = 100;
        using var queue = new CommandQueue(4, growable: true);
        queue.EnqueueGlyphs(1, Glyphs(0, 6));
        queue.EnqueueGlyphs(1, Glyphs(6, Long - 6));
        queue.Commit();
        var taken = new List<uint>();
        while (queue.TryDequeue(out CompositorCommand command))
        {
            foreach (PlacedGlyph glyph in queue.GlyphsOf(in command))
            {
                taken.Add(glyph.Glyph);
            }
        }

        await Assert.That(taken.SequenceEqual(Enumerable.Range(0, Long).Select(id => (uint)id))).IsTrue();
    }

    // A host that takes what waits as the ring fills gets the whole text, and its rings stay the size they were.
    [Test]
    public async Task ALongTextIsTakenByTheThreadThatSendsIt()
    {
        const int Long = 100, Room = 4;
        using var queue = new CommandQueue(Room);
        var taken = new List<uint>();
        queue.Full = Take;
        queue.EnqueueGlyphs(1, Glyphs(0, 6));
        queue.EnqueueGlyphs(1, Glyphs(6, Long - 6));
        queue.Commit();
        Take();
        await Assert.That(taken.SequenceEqual(Enumerable.Range(0, Long).Select(id => (uint)id))).IsTrue();
        await Assert.That(queue.Capacity).IsEqualTo(Room);

        void Take()
        {
            long limit = queue.DrainLimit();
            while (queue.TryDequeue(limit, out CompositorCommand command))
            {
                foreach (PlacedGlyph glyph in queue.GlyphsOf(in command))
                {
                    taken.Add(glyph.Glyph);
                }
            }
        }
    }

    // Two threads, and texts longer than the ring: the sender waits for room, and no glyph is written over unread.
    [Test]
    public async Task ATextLongerThanTheQueueArrivesWhole()
    {
        // Each text fills the queue some thirty times over, and a busy machine takes milliseconds to empty it once.
        const int Long = 1000, Texts = 20;
        using var queue = new CommandQueue(16);
        PlacedGlyph[] text = Glyphs(0, Long);
        Task<(int Taken, int Wrong)> reader = Task.Factory.StartNew(() =>
        {
            (int taken, int wrong) = (0, 0);
            while (taken < Long * Texts)
            {
                while (queue.TryDequeue(out CompositorCommand command))
                {
                    foreach (PlacedGlyph glyph in queue.GlyphsOf(in command))
                    {
                        wrong += glyph.Glyph == (uint)(taken % Long) ? 0 : 1;
                        taken++;
                    }
                }

                queue.WaitForWork(1);
            }

            return (taken, wrong);
        }, TaskCreationOptions.LongRunning);
        Task sender = Task.Factory.StartNew(() =>
        {
            for (int i = 0; i < Texts; i++)
            {
                queue.EnqueueGlyphs(1, text);
                queue.Commit();
            }
        }, TaskCreationOptions.LongRunning);

        await sender.WaitAsync(TimeSpan.FromSeconds(20));
        await Assert.That(await reader.WaitAsync(TimeSpan.FromSeconds(20))).IsEqualTo((Long * Texts, 0));
    }

    // A text goes in one command, however many lines it has. A run in another order (a paragraph's span) goes in that
    // order.
    [Test]
    public async Task ATextsGlyphsGoInOnePiece()
    {
        const int FirstLine = 7;
        LayoutGlyph[] glyphs =
        [
            .. Enumerable.Range(0, 9)
                .Select(place => new LayoutGlyph { Glyph = 1, X = place, Y = place < FirstLine ? 10 : 20 }),
        ];
        int[] backwards = [.. Enumerable.Range(0, glyphs.Length).Reverse()];
        var sink = new RecordingSink();
        var sender = new Sender(sink);
        sender.Send(CompositorCommand.Create(1, 0));
        sender.Send(CompositorCommand.Text(1, glyphs.Length, 0, 12, 0));
        sender.Glyphs(1, glyphs, 100, 0);
        await Assert.That(sink.Count(CommandKind.TextGlyphs)).IsEqualTo(1);
        await Assert.That(sink.Compositor.GetGlyphAt(1, 8)).IsEqualTo(new Vector2(108, 20));

        sender.Send(CompositorCommand.Text(1, glyphs.Length, 0, 12, 0));
        sender.Glyphs(1, glyphs, backwards, 100, 0);
        await Assert.That(sink.Count(CommandKind.TextGlyphs)).IsEqualTo(2);
        await Assert.That(sink.Compositor.GetGlyphAt(1, 0)).IsEqualTo(new Vector2(108, 20));
        await Assert.That(sink.Compositor.GetGlyphAt(1, 8)).IsEqualTo(new Vector2(100, 10));
    }

    // A visual moved up by another's removal, or made again after its own, still gets its glyphs, and one that's gone
    // gets none.
    [Test]
    public async Task GlyphsFindTheirVisualAfterItMovesOrGoes()
    {
        var compositor = new Compositor();
        var scene = new CushtyUI.Scene.Scene();
        void Write(int visual, float x)
        {
            compositor.Apply(CompositorCommand.Text(visual, 1, 0, 12, 0));
            compositor.AddGlyphs(visual, [new PlacedGlyph { Glyph = 1, X = x }]);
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
        compositor.AddGlyphs(2, [new PlacedGlyph { Glyph = 1, X = 99 }]);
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
