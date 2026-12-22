using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Hosting;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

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
    public async Task ACommandGivesBackTheGlyphsAddedToIt()
    {
        uint[] glyphs = [7, 0xFFFF_FFFF, 0x7FA0_0001]; // the last two would be NaNs, read as numbers
        CompositorCommand command = CompositorCommand.Glyphs(5, 12.5f);
        for (int i = 0; i < glyphs.Length; i++)
        {
            command.AddGlyph(glyphs[i], i * 10);
        }

        await Assert.That((int)command.GlyphCount).IsEqualTo(CompositorCommand.MaxGlyphs);
        await Assert.That(command.Value).IsEqualTo(new Vector4(0, 10, 20, 12.5f));
        for (int i = 0; i < glyphs.Length; i++)
        {
            await Assert.That(command.GlyphAt(i)).IsEqualTo(glyphs[i]);
        }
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
