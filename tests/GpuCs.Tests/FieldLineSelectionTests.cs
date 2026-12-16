using System.Numerics;
using GpuCs.Hosting;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

public class FieldLineSelectionTests
{
    // A triple click in a multiline field selects the line under it, through its line break, as code editors do, and
    // scrolls nowhere, the bottom line in view included; dragging on takes whole lines, down or up. A single-line field
    // still selects everything.
    [Test]
    public async Task ATripleClickSelectsTheLineAndDraggingTakesWholeLines()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var code = new TextEditor { Multiline = true };
        string text = string.Join("\n", Enumerable.Range(1, 40).Select(line => $"line {line}"));
        code.SetText(text);
        var name = new TextEditor();
        name.SetText("Ada Lovelace");
        var app = new SceneApp(ui =>
        {
            ui.Root.Pad(16).Gap(8);
            ui.TextField(code, "Code").Size(300, 150).Label("Code");
            ui.TextField(name, "Name").Width(300).Label("Name");
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 260, Fonts = fonts });
        host.Settle();
        RectF field = host.Find("Code", Role.TextField).Bounds;
        TextLayout layout = app.Tree.GetTextLayout(host.Find("Code", Role.TextField).VisualId)!;
        float row = layout.Lines[1].Top - layout.Lines[0].Top;
        float Line(int line) => field.Y + 6 + (row * line) + (row / 2);

        // Line 3 ("line 3\n").
        host.Click(field.X + 30, Line(2));
        host.Click(field.X + 30, Line(2), clicks: 2);
        host.Click(field.X + 30, Line(2), clicks: 3);
        host.Settle();
        int third = text.IndexOf("line 3", StringComparison.Ordinal);
        await Assert.That((code.SelectionStart, code.SelectionEnd)).IsEqualTo((third, third + "line 3\n".Length));
        await Assert.That(Scrolled(host).Y).IsEqualTo(0f);

        // A word double clicked twice (presses 3 and 4 of one run) and a fifth press keep the line, still not scrolled.
        host.Click(field.X + 30, Line(2), clicks: 4);
        host.Click(field.X + 30, Line(2), clicks: 5);
        host.Settle();
        await Assert.That((code.SelectionStart, code.SelectionEnd)).IsEqualTo((third, third + "line 3\n".Length));
        await Assert.That(Scrolled(host).Y).IsEqualTo(0f);

        // The bottom line in view: its selection ends on the line below, out of view, and still nothing scrolls.
        int bottom = (int)((field.Height - 12) / row) - 1;
        host.Click(field.X + 30, Line(bottom), clicks: 3);
        host.Settle();
        int last = text.IndexOf($"line {bottom + 1}\n", StringComparison.Ordinal);
        await Assert.That(code.SelectionStart).IsEqualTo(last);
        await Assert.That(Scrolled(host).Y).IsEqualTo(0f);

        // Held after the third press, it takes whole lines down, and up past where it began.
        host.PointerDown(field.X + 30, Line(2), clicks: 3);
        host.PointerMove(field.X + 10, Line(4));
        int fifthEnd = text.IndexOf("line 6", StringComparison.Ordinal);
        await Assert.That((code.SelectionStart, code.SelectionEnd)).IsEqualTo((third, fifthEnd));
        host.PointerMove(field.X + 50, Line(0));
        host.PointerUp(field.X + 50, Line(0));
        await Assert.That((code.SelectionStart, code.SelectionEnd)).IsEqualTo((0, third + "line 3\n".Length));

        RectF single = host.Find("Name", Role.TextField).Bounds;
        host.Click(single.X + 30, single.Center.Y);
        host.Click(single.X + 30, single.Center.Y, clicks: 2);
        host.Click(single.X + 30, single.Center.Y, clicks: 3);
        host.Settle();
        await Assert.That((name.SelectionStart, name.SelectionEnd)).IsEqualTo((0, name.Text.Length));
        await Assert.That(host.Check()).IsEmpty();
    }

    private static Vector2 Scrolled(HeadlessHost host)
    {
        host.Snapshot.TryGetScrollOffset(host.Find("Code", Role.TextField).VisualId, out Vector2 offset);
        return offset;
    }
}
