using System.Numerics;
using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// A multi-line field grows with its text; given a height, it scrolls the rest itself, with a bar, the wheel and the
// caret kept in view, as a textarea does. It used to grow past its box and cut the text off, the caret out of sight.
public class MultilineFieldTests
{
    private readonly record struct FMsg(int Id);

    private sealed class FieldApp(float? height) : UiApp<FMsg>
    {
        public readonly TextEditor Notes = new(4096) { Multiline = true };
        protected override void Render(Ui<FMsg> ui)
        {
            ui.Root.Padding(10).Gap(10);
            Element<FMsg> field = ui.TextField(Notes, "Notes").Key(1).Width(300);
            if (height is float fixedHeight)
            {
                field.Height(fixedHeight);
            }

            ui.Text("Below").Key(2);
        }
        protected override void Update(UiContext ui, FMsg msg) { }
    }

    private static string Lines(int from, int to) =>
        string.Join('\n', Enumerable.Range(from, to - from + 1).Select(index => $"Line {index}"));

    [Test]
    public async Task AFieldWithAHeightScrollsToTheCaretAndTakesTheWheel()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FieldApp(100);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        host.Click("Notes", Role.TextField);
        host.Type(Lines(1, 20)); // the caret ends on the last line
        host.Settle();

        int id = host.Find("Notes", Role.TextField).VisualId;
        host.Snapshot.TryGetBounds(id, out RectF box);
        await Assert.That(box.Height).IsEqualTo(100f); // it kept its height
        host.Snapshot.TryGetScrollOffset(id, out Vector2 end);
        await Assert.That(end.Y).IsGreaterThan(200f); // scrolled down to the caret on line 20

        // A click near the bottom lands on a line near the end, not on line 4 or so where the box would be unscrolled.
        host.Click(box.X + 40, box.Bottom - 14);
        host.Settle();
        int line = app.Notes.Text[..app.Notes.Caret].Count('\n') + 1;
        await Assert.That(line).IsGreaterThanOrEqualTo(18);

        // The wheel scrolls the field, not what is round it, back to the top.
        host.Wheel(box.X + 40, box.Y + 40, 0, -2000);
        host.Settle();
        host.Snapshot.TryGetScrollOffset(id, out Vector2 top);
        await Assert.That(top.Y).IsEqualTo(0f);

        // The bar is drawn: a thumb down the right edge, part of the height, where these short lines never reach.
        await Assert.That(ThumbRows(host, box)).IsGreaterThan(5).And.IsLessThan((int)box.Height - 10);
    }

    // Rows where the pixel 5 px in from the field's right edge differs from the field's fill 40 px in.
    private static int ThumbRows(HeadlessHost host, RectF box)
    {
        GpuCs.Diagnostics.RgbaImage image = host.Capture();
        int rows = 0;
        for (int y = (int)box.Y + 3; y < (int)box.Bottom - 3; y++)
        {
            Span<byte> bar = image.Pixel((int)box.Right - 5, y), fill = image.Pixel((int)box.Right - 40, y);
            if (Math.Abs(bar[0] - fill[0]) + Math.Abs(bar[1] - fill[1]) + Math.Abs(bar[2] - fill[2]) > 30)
            {
                rows++;
            }
        }

        return rows;
    }

    [Test]
    public async Task AFieldWithoutAHeightGrowsWithItsText()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FieldApp(null);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 600, Fonts = fonts });
        host.Settle();
        int id = host.Find("Notes", Role.TextField).VisualId;
        host.Snapshot.TryGetBounds(id, out RectF one);
        host.Click("Notes", Role.TextField);
        host.Type(Lines(1, 6));
        host.Settle();
        host.Snapshot.TryGetBounds(id, out RectF six);
        await Assert.That(six.Height).IsGreaterThan(one.Height * 3);
        host.Snapshot.TryGetScrollOffset(id, out Vector2 offset);
        await Assert.That(offset.Y).IsEqualTo(0f);
    }

    [Test]
    public async Task EnterSendsAndShiftEnterStartsANewLine()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ComposerApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        host.Settle();
        var box = host.Find("Message").Bounds.Center;
        host.Click(box.X, box.Y);
        host.Type("Running late");
        host.Key(Keys.Enter, KeyModifiers.Shift);
        host.Type("ten minutes");
        await Assert.That(app.Box.Text.ToString()).IsEqualTo("Running late\nten minutes");
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Sent.Count).IsEqualTo(1);
        await Assert.That(app.Sent[0]).IsEqualTo("Running late\nten minutes");
        await Assert.That(app.Box.Text.Length).IsEqualTo(0);
    }

    private sealed class ComposerApp : UiApp<SubMsg>
    {
        public readonly TextEditor Box = new(256) { Multiline = true, EnterSends = true };
        public readonly KeyState Keys = new();
        public readonly List<string> Sent = [];

        protected override void Render(Ui<SubMsg> ui)
        {
            ui.Root.Fill(new ColorF(0, 0, 0, 1)).Padding(10);
            ui.TextField(Box, "Message").Key("box").Width(300).Label("Message").OnKey(Keys, new SubMsg(1));
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
            if (message.Act != 1)
            {
                return;
            }

            if (Keys.Is(GpuCs.Platform.Keys.Enter))
            {
                Sent.Add(Box.Text.ToString());
                Box.SetText("");
            }
            else
            {
                Keys.Handled = false;
            }
        }
    }
}
