using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// What porting a chat app's terminal drawer (screen 6) found missing: typed text reaching an element
/// that isn't a text field, a terminal's screen kept from a program's output (colours, cursor moves, erasing,
/// scrollback, the alternate screen), and an element drawing it a row a line.
/// </summary>
public class TerminalTests
{
    public readonly record struct TermMsg(int Value);

    internal sealed class TypingApp : UiApp<TermMsg>
    {
        public readonly TextState Typed = new();
        public readonly System.Text.StringBuilder Received = new();

        protected override void Render(Ui<TermMsg> ui)
        {
            ui.Box(key: "surface", label: "Surface", width: 200, height: 100)
                .Focusable()
                .OnText(Typed, new TermMsg(1));
        }

        protected override void Update(UiContext ui, TermMsg message)
        {
            if (message.Value == 1)
                Received.Append(Typed.Text);
        }
    }

    [Test]
    public async Task AFocusedElementThatIsntAFieldGetsWhatsTyped()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TypingApp();
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        host.Focus("Surface");
        host.Type("ls -l");
        await Assert.That(app.Received.ToString()).IsEqualTo("ls -l");
    }

    [Test]
    public async Task ABufferKeepsColoursAndMovesAsAProgramWritesThem()
    {
        var buffer = new TerminalBuffer(20, 4, scrollback: 10);
        buffer.Write("ab\x1b[31mcd\x1b[0m\x1b[1;34mE\x1b[m");
        TerminalStyle[] styles = buffer.LineStyles(buffer.ScreenStart).ToArray();
        await Assert.That(buffer.LineString(buffer.ScreenStart)).IsEqualTo("abcdE");
        await Assert.That(styles[0].Foreground.IsDefault).IsTrue();
        await Assert.That(styles[2].Foreground).IsEqualTo(TerminalColor.Palette(1));
        await Assert.That(styles[4].Foreground).IsEqualTo(TerminalColor.Palette(4));
        await Assert.That(styles[4].Attributes).IsEqualTo(TerminalAttributes.Bold);

        // 256 colours and RGB, foreground and background.
        buffer.Write("\r\n\x1b[38;5;208mx\x1b[48;2;1;2;3my");
        styles = buffer.LineStyles(buffer.ScreenStart + 1).ToArray();
        await Assert.That(styles[0].Foreground).IsEqualTo(TerminalColor.Palette(208));
        await Assert.That(styles[1].Background).IsEqualTo(TerminalColor.Rgb(1, 2, 3));

        // Back to the first line's third cell and over it; then the rest of the line erased.
        buffer.Write("\x1b[0m\x1b[1;3HZ\x1b[K");
        await Assert.That(buffer.LineString(buffer.ScreenStart)).IsEqualTo("abZ");
        await Assert.That((buffer.CursorRow, buffer.CursorColumn)).IsEqualTo((0, 3));

        // Carriage return and backspace move without writing.
        buffer.Write("\r\bQ");
        await Assert.That(buffer.LineString(buffer.ScreenStart)).IsEqualTo("QbZ");
    }

    [Test]
    public async Task LinesScrollIntoTheScrollbackAndTheOldestGo()
    {
        var buffer = new TerminalBuffer(10, 3, scrollback: 2);
        for (int i = 0; i < 8; i++)
            buffer.Write($"line{i}\r\n");
        // 3 on screen and 2 kept above: the oldest 4 dropped, rows keyed by their number since the start.
        await Assert.That(buffer.LineCount).IsEqualTo(5);
        await Assert.That(buffer.Dropped).IsEqualTo(4L);
        await Assert.That(buffer.LineString(0)).IsEqualTo("line4");
        await Assert.That(buffer.LineString(buffer.ScreenStart + 1)).IsEqualTo("line7");
        await Assert.That(buffer.CursorRow).IsEqualTo(2);
    }

    [Test]
    public async Task TheAlternateScreenComesAndGoesLeavingTheMainOne()
    {
        var buffer = new TerminalBuffer(10, 3, scrollback: 5);
        buffer.Write("shell");
        buffer.Write("\x1b[?1049h\x1b[2J\x1b[Hvim");
        await Assert.That(buffer.AlternateScreen).IsTrue();
        await Assert.That(buffer.LineCount).IsEqualTo(3);
        await Assert.That(buffer.LineString(0)).IsEqualTo("vim");
        buffer.Write("\x1b[?1049l");
        await Assert.That(buffer.AlternateScreen).IsFalse();
        await Assert.That(buffer.LineString(buffer.ScreenStart)).IsEqualTo("shell");
        await Assert.That(buffer.CursorColumn).IsEqualTo(5);
    }

    [Test]
    public async Task AWideBufferWrapsAtItsLastColumn()
    {
        var buffer = new TerminalBuffer(4, 3, scrollback: 5);
        buffer.Write("abcdef");
        await Assert.That(buffer.LineString(buffer.ScreenStart)).IsEqualTo("abcd");
        await Assert.That(buffer.LineString(buffer.ScreenStart + 1)).IsEqualTo("ef");
    }

    internal sealed class DrawApp : UiApp<TermMsg>
    {
        public readonly TerminalBuffer Buffer = new(40, 6, scrollback: 100);

        protected override void Render(Ui<TermMsg> ui) =>
            ui.Terminal(
                Buffer,
                TerminalColors.For(ui.Theme),
                FontId.Regular,
                FontId.Bold,
                key: "term",
                label: "Terminal",
                fillWidth: true,
                fillHeight: true);

        protected override void Update(UiContext ui, TermMsg message)
        {
        }
    }

    [Test]
    public async Task ATerminalDrawsItsCellsColoursAndCursor()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new DrawApp { Theme = Theme.Dark };
        app.Buffer.Write("\x1b[41m    \x1b[0m ok");
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        host.Settle();
        RgbaImage shot = host.Capture();

        // The red-backed cells at the first row's start, VS Code's red, inside the 4 px padding.
        byte[] red = shot.Pixel(8, 12).ToArray();
        await Assert.That((int)red[0]).IsGreaterThan(180);
        await Assert.That((int)red[1]).IsLessThan(80);

        // The cursor after "ok": a block in the cursor's light blue (#b4cbff), past the red cells.
        int lastRed = -1;
        int cursorAt = -1;
        for (int x = 0; x < shot.Width; x++)
        {
            byte[] pixel = shot.Pixel(x, 12).ToArray();
            if (pixel[0] > 180 && pixel[1] < 80)
                lastRed = x;
            if (cursorAt < 0 && pixel[2] > 240 && pixel[2] - pixel[0] > 50)
                cursorAt = x;
        }
        await Assert.That(lastRed).IsGreaterThan(4);
        await Assert.That(cursorAt).IsGreaterThan(lastRed);

        // Only the rows on screen are described, however long the scrollback.
        for (int i = 0; i < 90; i++)
            app.Buffer.Write("\r\nmore");
        host.Settle();
        await Assert.That(host.Find("Terminal").Bounds.Height).IsEqualTo(200f);
        await Assert.That(Count(host.Elements, host.Elements.InspectRoot)).IsLessThan(40);
    }

    private static int Count(IElementInspector tree, int id)
    {
        int count = 1;
        for (int child = tree.InspectFirstChild(id); child >= 0; child = tree.InspectNextSibling(child))
            count += Count(tree, child);
        return count;
    }

    [Test]
    public async Task AskingForTheSameThemesColoursAllocatesNothing()
    {
        Theme theme = Theme.Dark;
        TerminalColors first = TerminalColors.For(theme);
        for (int i = 0; i < 3; i++)
            _ = TerminalColors.For(theme);
        long before = GC.GetAllocatedBytesForCurrentThread();
        TerminalColors again = TerminalColors.For(theme);
        long after = GC.GetAllocatedBytesForCurrentThread();
        await Assert.That(ReferenceEquals(first, again)).IsTrue();
        await Assert.That(after - before).IsEqualTo(0L);
    }
}
