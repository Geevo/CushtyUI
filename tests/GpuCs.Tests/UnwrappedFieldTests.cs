using System.Numerics;
using GpuCs.Diagnostics;
using GpuCs.Hosting;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

public class UnwrappedFieldTests
{
    private static readonly string LongLine = string.Concat(Enumerable.Repeat("a long line of code ", 30));

    private static (HeadlessHost Host, TextEditor Code, FontLibrary Fonts) Make()
    {
        FontLibrary fonts = Headless.BundledFonts();
        var code = new TextEditor { Multiline = true };
        code.SetText(LongLine + "\n" + string.Join("\n", Enumerable.Range(2, 30).Select(line => $"line {line}")));
        var app = new SceneApp(ui =>
        {
            ui.Root.Pad(16);
            ui.TextField(code, "Code").Size(300, 150).Label("Code").LineNumbers().Wrap(false);
        });
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 220, Fonts = fonts });
        host.Settle();
        return (host, code, fonts);
    }

    private static Vector2 Scrolled(HeadlessHost host)
    {
        host.Snapshot.TryGetScrollOffset(host.Find("Code", Role.TextField).VisualId, out Vector2 offset);
        return offset;
    }

    // The gutter's pixels, from the field's border to just short of where its text starts, above the bar across.
    private static byte[] Gutter(HeadlessHost host, RectF field)
    {
        RgbaImage image = host.Capture();
        var pixels = new List<byte>();
        for (int y = (int)field.Y + 4; y < (int)field.Bottom - 16; y++)
        {
            for (int x = (int)field.X + 2; x < (int)field.X + 24; x++)
            {
                pixels.AddRange(image.Pixel(x, y).ToArray());
            }
        }

        return [.. pixels];
    }

    // A multiline field not wrapped keeps its width and scrolls a long line across: the caret is followed to the end
    // of it, a click lands on the text scrolled there, the line numbers stay where they were, and Shift and the wheel
    // scroll it across too.
    [Test]
    public async Task AFieldNotWrappedScrollsItsLongLinesAcross()
    {
        (HeadlessHost host, TextEditor code, FontLibrary fonts) = Make();
        using FontLibrary owned = fonts;
        using HeadlessHost running = host;
        RectF field = host.Find("Code", Role.TextField).Bounds;
        await Assert.That(field.Width).IsEqualTo(300f);

        host.Click(field.X + 100, field.Y + 40);
        host.Key(Keys.Home, KeyModifiers.Ctrl);
        host.Settle();
        byte[] gutter = Gutter(host, field);
        host.Key(Keys.End);
        host.Settle();
        await Assert.That(code.Caret).IsEqualTo(LongLine.Length);
        await Assert.That(Scrolled(host).X).IsGreaterThan(1000f);
        await Assert.That(Gutter(host, field).SequenceEqual(gutter)).IsTrue();

        // A click halfway across the first line lands far along it, where it's scrolled to.
        host.Click(field.X + (field.Width / 2), field.Y + 14);
        host.Settle();
        await Assert.That(code.Caret).IsGreaterThan(LongLine.Length / 2);

        host.Key(Keys.Home);
        host.Settle();
        await Assert.That(Scrolled(host).X).IsEqualTo(0f);
        host.Wheel(field.X + (field.Width / 2), field.Y + (field.Height / 2), 0, 120, KeyModifiers.Shift);
        host.Settle();
        await Assert.That(Scrolled(host).X).IsGreaterThan(0f);
        await Assert.That(Scrolled(host).Y).IsEqualTo(0f);
        await Assert.That(host.Check()).IsEmpty();
    }
}
