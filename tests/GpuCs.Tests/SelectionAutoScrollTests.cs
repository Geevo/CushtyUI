using GpuCs.Desktop;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

internal readonly record struct ReaderMsg(int Kind);

// A column of 200 selectable lines 20 px tall in a box 200 px tall: one Scroll() box, or a reader that scrolls itself
// by its OnWheel and keeps only the ten lines on screen in the tree.
internal sealed class LinesApp : UiApp<ReaderMsg>
{
    public const int Lines = 200;
    public const float LineHeight = 20;
    public const float ViewHeight = 200;
    public bool SelfScrolls;
    public int Top;
    private readonly WheelState _wheel = new();
    private float _carry;

    protected override void Render(Ui<ReaderMsg> ui)
    {
        ui.Root.Padding(0);
        if (!SelfScrolls)
        {
            using (ui.Column(key: "view", role: Role.Group, label: "Text", width: 300, height: ViewHeight)
                .Scroll()
                .Selectable())
            {
                for (int line = 0; line < Lines; line++)
                {
                    ui.Text($"Line {line}", key: line + 1, height: LineHeight);
                }
            }

            return;
        }

        using (ui.Column(key: "view", role: Role.Group, label: "Text", width: 300, height: ViewHeight)
            .ScrollsItself()
            .OnWheel(_wheel, new ReaderMsg(1)))
        {
            using (ui.Column(key: "rows", fillWidth: true).Selectable())
            {
                int last = Math.Min(Lines, Top + (int)(ViewHeight / LineHeight));
                for (int line = Top; line < last; line++)
                {
                    ui.Text($"Line {line}", key: line + 1, height: LineHeight);
                }
            }
        }
    }

    protected override void Update(UiContext ui, ReaderMsg message)
    {
        _carry += _wheel.Delta.Y;
        int lines = (int)(_carry / LineHeight);
        _carry -= lines * LineHeight;
        Top = Math.Clamp(Top + lines, 0, Lines - (int)(ViewHeight / LineHeight));
    }
}

public class SelectionAutoScrollTests
{
    private static string Selected(LinesApp app)
    {
        char[] buffer = new char[64];
        int length = app.Tree.GetSelectedText(ref buffer);
        return new string(buffer, 0, length);
    }

    private static HeadlessHost Host(LinesApp app, FontLibrary fonts)
    {
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 320, Height = 260, Fonts = fonts });
        host.Settle();
        return host;
    }

    // A selection dragged below a Scroll() box scrolls it while the button is held, and takes in the lines it brings.
    [Test]
    public async Task ASelectionDraggedPastAScrollBoxsEdgeScrollsIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LinesApp();
        using HeadlessHost host = Host(app, fonts);
        host.PointerDown(1, (2 * LinesApp.LineHeight) + 10);
        host.PointerMove(20, LinesApp.ViewHeight + 100);
        host.Advance(1);
        host.PointerUp(20, LinesApp.ViewHeight + 100);
        string selected = Selected(app);
        await Assert.That(selected).StartsWith("Line 2\n");
        await Assert.That(selected).Contains("Line 30\n").Because(selected.Length.ToString());
    }

    // A reader that scrolls itself is sent its wheel message while a selection is dragged past its edge, and the
    // selection keeps its start in a line that left the tree, so it runs from the top of what's shown to the pointer
    // and has its start back when the line returns.
    [Test]
    public async Task ASelectionDraggedPastABoxThatScrollsItselfWheelsItAndKeepsItsStart()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LinesApp { SelfScrolls = true };
        using HeadlessHost host = Host(app, fonts);
        host.PointerDown(1, (2 * LinesApp.LineHeight) + 10);
        host.PointerMove(20, LinesApp.ViewHeight + 100);
        host.Advance(1);
        host.PointerUp(20, LinesApp.ViewHeight + 100);
        int top = app.Top;
        string scrolled = Selected(app);
        await Assert.That(top).IsGreaterThan(20);
        await Assert.That(scrolled).StartsWith($"Line {top}\n").Because(scrolled);
        await Assert.That(scrolled).Contains($"Line {top + 8}\n").Because(scrolled);

        host.Wheel(20, 100, 0, -10_000);
        host.Settle();
        await Assert.That(app.Top).IsEqualTo(0);
        string back = Selected(app);
        await Assert.That(back).StartsWith("Line 2\n").Because(back);
        await Assert.That(back.TrimEnd()).EndsWith("Line 9").Because(back);
    }

    // The further past the edge a selection is held the faster it scrolls, 10 px a second for each px past it, from
    // 80 px a second at the edge to 4,000: held 20 px below the reader for a second it moves about 200 px, 10 lines,
    // and 200 px below, about 2,000, 100 lines.
    [Test]
    [Arguments(20f, 7, 13)]
    [Arguments(200f, 90, 110)]
    public async Task ASelectionHeldFurtherPastTheEdgeScrollsFaster(float past, int fewest, int most)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LinesApp { SelfScrolls = true };
        using HeadlessHost host = Host(app, fonts);
        host.PointerDown(1, (2 * LinesApp.LineHeight) + 10);
        host.PointerMove(20, LinesApp.ViewHeight + past);
        host.Advance(1);
        host.PointerUp(20, LinesApp.ViewHeight + past);
        await Assert.That(app.Top).IsBetween(fewest, most);
    }

    // A script's held drag stops waiting once what it is in scrolls, which goes on until the button is let go, so
    // advance runs it as long as asked rather than the drag waiting it out to the end of the text.
    [Test]
    public async Task AScriptsHeldDragPastAnEdgeScrollsAsTheClockAdvances()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LinesApp { SelfScrolls = true };
        using HeadlessHost host = Host(app, fonts);
        var output = new StringWriter { NewLine = "\n" };
        int code = HeadlessScript.Execute(
            host,
            new StringReader("drag 1 50 20 300 hold\n"),
            output,
            interactive: false);
        int held = app.Top;
        code += HeadlessScript.Execute(host, new StringReader("advance 1\n"), output, interactive: false);
        code += HeadlessScript.Execute(host, new StringReader("release\n"), output, interactive: false);
        await Assert.That(code).IsEqualTo(0).Because(output.ToString());
        await Assert.That(held).IsLessThan(5);
        await Assert.That(app.Top).IsBetween(20, 100);
    }

    // A selection whose lines both leave the tree, a jump of a screen or more, is whole again when they come back.
    [Test]
    public async Task ASelectionWhoseLinesLeaveAndComeBackIsKept()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LinesApp { SelfScrolls = true };
        using HeadlessHost host = Host(app, fonts);
        host.DragTo(1, (2 * LinesApp.LineHeight) + 10, 1, (6 * LinesApp.LineHeight) + 10);
        string before = Selected(app);
        await Assert.That(before).IsEqualTo("Line 2\nLine 3\nLine 4\nLine 5\n");

        host.Wheel(20, 100, 0, 10_000);
        host.Settle();
        await Assert.That(app.Top).IsGreaterThan(100);
        host.Wheel(20, 100, 0, -10_000);
        host.Settle();
        await Assert.That(app.Top).IsEqualTo(0);
        await Assert.That(Selected(app)).IsEqualTo(before);
    }
}
