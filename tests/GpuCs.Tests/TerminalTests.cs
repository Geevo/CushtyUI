using GpuCs.Diagnostics;
using GpuCs.Hosting;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// A terminal's screen kept from a program's output (colours, cursor moves, erasing,
/// scrollback, the alternate screen), and an element drawing it a row a line.
/// </summary>
public class TerminalTests
{
    public readonly record struct TermMsg(int Value);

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
        {
            buffer.Write($"line{i}\r\n");
        }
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

    // A cell a UTF-16 unit, a character past U+FFFF in the last column wrapped between its halves, leaving two lines
    // no encoding can hold. It wraps whole, and a buffer one column wide, which can't hold it, shows U+FFFD.
    [Test]
    public async Task ACharacterPastUFFFFWrapsWhole()
    {
        var strict = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        var buffer = new TerminalBuffer(4, 3, scrollback: 5);
        buffer.Write("abc\U0001F600d");
        await Assert.That(buffer.LineString(buffer.ScreenStart)).IsEqualTo("abc ");
        await Assert.That(buffer.LineString(buffer.ScreenStart + 1)).IsEqualTo("\U0001F600d");
        for (int line = 0; line < buffer.LineCount; line++)
        {
            _ = strict.GetByteCount(buffer.LineString(line));
        }

        var narrow = new TerminalBuffer(1, 3, scrollback: 5);
        narrow.Write("\U0001F600a");
        await Assert.That(narrow.LineString(narrow.ScreenStart)).IsEqualTo("\uFFFD");
        await Assert.That(narrow.LineString(narrow.ScreenStart + 1)).IsEqualTo("a");
    }

    // Resized in the alternate screen, the main one kept its size: taller, ScreenStart went below 0 back on it and the
    // next write threw; wider, its lines were too short for what was written past the old width.
    [Test]
    public async Task AResizeInTheAlternateScreenResizesTheMainOne()
    {
        var taller = new TerminalBuffer(10, 3, scrollback: 5);
        taller.Write("$ vim\r\n");
        taller.Write("\x1b[?1049h\x1b[2J\x1b[Hvim");
        taller.Resize(10, 6);
        taller.Write("\x1b[?1049l");
        await Assert.That(taller.ScreenStart).IsGreaterThanOrEqualTo(0);
        taller.Write("$ ls\r\n$ ");
        await Assert.That(taller.LineString(taller.ScreenStart)).IsEqualTo("$ vim");
        await Assert.That(taller.LineString(taller.ScreenStart + 1)).IsEqualTo("$ ls");

        var wider = new TerminalBuffer(4, 3, scrollback: 5);
        wider.Write("\x1b[?1049h");
        wider.Resize(12, 3);
        wider.Write("\x1b[?1049l");
        wider.Write("abcdefghij");
        await Assert.That(wider.LineString(wider.ScreenStart)).IsEqualTo("abcdefghij");
    }

    // An edit of one cell of a character past U+FFFF (written over, erased or deleted) left its other half alone,
    // text no encoding holds: that half becomes a blank.
    [Test]
    [Arguments(1, "x", "x !")]
    [Arguments(1, "\x1b[X", "  !")]
    [Arguments(1, "\x1b[K", "")]
    [Arguments(1, "\x1b[P", " !")]
    [Arguments(1, "\x1b[@", " \U0001F600!")]
    [Arguments(2, "x", " x!")]
    [Arguments(2, "\x1b[X", "  !")]
    [Arguments(2, "\x1b[K", "")]
    [Arguments(2, "\x1b[P", " !")]
    [Arguments(2, "\x1b[@", "   !")]
    public async Task AnEditOfHalfACharacterPastUFFFFLeavesNoHalf(int column, string edit, string expected)
    {
        var strict = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        var buffer = new TerminalBuffer(10, 3, scrollback: 5);
        buffer.Write($"\U0001F600!\x1b[{column}G");
        buffer.Write(edit);
        string line = buffer.LineString(buffer.ScreenStart);
        _ = strict.GetByteCount(line);
        await Assert.That(line.TrimEnd()).IsEqualTo(expected.TrimEnd());
    }

    internal sealed class DrawApp : ComponentApp<TermMsg>
    {
        public readonly TerminalBuffer Buffer = new(40, 6, scrollback: 100);

        protected override void Render() =>
            Terminal(
                Buffer, TerminalColors.For(Colors), FontId.Regular, FontId.Bold, id: "term", label: "Terminal")
                .FillWidth().FillHeight();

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
            {
                lastRed = x;
            }

            if (cursorAt < 0 && pixel[2] > 240 && pixel[2] - pixel[0] > 50)
            {
                cursorAt = x;
            }
        }

        await Assert.That(lastRed).IsGreaterThan(4);
        await Assert.That(cursorAt).IsGreaterThan(lastRed);

        // Only the rows on screen are described, however long the scrollback.
        for (int i = 0; i < 90; i++)
        {
            app.Buffer.Write("\r\nmore");
        }

        host.Settle();
        await Assert.That(host.Find("Terminal").Bounds.Height).IsEqualTo(200f);
        await Assert.That(Count(host.Elements, host.Elements.InspectRoot)).IsLessThan(40);
    }

    private static int Count(IElementInspector tree, int id)
    {
        int count = 1;
        for (int child = tree.InspectFirstChild(id); child >= 0; child = tree.InspectNextSibling(child))
        {
            count += Count(tree, child);
        }

        return count;
    }

    [Test, NotInParallel] // allocation counters
    public async Task AskingForTheSameThemesColoursAllocatesNothing()
    {
        Theme theme = Theme.Dark;
        TerminalColors first = TerminalColors.For(theme);
        for (int i = 0; i < 3; i++)
        {
            // Another dark theme asked for between, as by a second window: it has colours of its own.
            _ = TerminalColors.For(theme with { Background = ColorF.Black });
            _ = TerminalColors.For(theme);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        TerminalColors again = TerminalColors.For(theme);
        long after = GC.GetAllocatedBytesForCurrentThread();
        await Assert.That(ReferenceEquals(first, again)).IsTrue();
        await Assert.That(after - before).IsEqualTo(0L);
    }
}
