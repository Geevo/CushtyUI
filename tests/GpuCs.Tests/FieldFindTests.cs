using System.Diagnostics;
using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Hosting;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

public class FieldFindTests
{
    // An editor's find selected a match in its code field and scrolled to it, but with the focus in the find box the
    // field drew no selection, so the match couldn't be seen. A field's selection now stays, paler, while the focus is
    // elsewhere, and TextMatches highlights what a search found behind the text, the current match twice as strong.
    [Test]
    public async Task AFieldKeepsItsSelectionAndShowsItsMatchesWhileTheFindBoxHasTheFocus()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        const string Source = "alpha beta alpha gamma\nalpha delta";
        var code = new TextEditor { Multiline = true };
        code.SetText(Source);
        var find = new TextEditor();
        TextMatch[] matches = [new(0, 5), new(11, 5), new(23, 5)];
        var app = new SceneApp(ui =>
        {
            ui.Root.Pad(16).Gap(8);
            ui.TextField(code, "Code").Size(300, 100).Label("Code").TextMatches(matches, current: 1);
            ui.TextField(find, "Find").Width(300).Label("Find");
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 220, Fonts = fonts });
        host.Settle();
        int visual = host.Find("Code", Role.TextField).VisualId;
        var rects = new Vector4[16];

        // Three matches, the current one twice over.
        await Assert.That(host.Compositor.GetTextRects(visual, CommandKind.MatchRect, rects)).IsEqualTo(4);

        // Focused, the field's selection is its own caret's; no inactive one.
        RectF field = host.Find("Code", Role.TextField).Bounds;
        host.Click(field.Right - 20, field.Bottom - 10);
        code.Select(11, 16);
        app.Rerender();
        host.Settle();
        await Assert.That(host.Compositor.GetTextRects(visual, CommandKind.InactiveSelectRect, rects)).IsEqualTo(0);

        // The find box takes the focus: the selection stays, paler, over the current match, and the matches stay.
        RectF box = host.Find("Find", Role.TextField).Bounds;
        host.Click(box.Center.X, box.Center.Y);
        host.Settle();
        await Assert.That(host.Compositor.GetTextRects(visual, CommandKind.InactiveSelectRect, rects)).IsEqualTo(1);
        float selectedX = rects[0].X;
        float selectedWidth = rects[0].Z;
        await Assert.That(host.Compositor.GetTextRects(visual, CommandKind.MatchRect, rects)).IsEqualTo(4);
        await Assert.That(rects[1].X).IsEqualTo(selectedX);
        await Assert.That(rects[1].Z).IsEqualTo(selectedWidth);
        await Assert.That(host.Check()).IsEmpty();

        // Back in the field, its selection is its caret's again.
        host.Key(Keys.Tab, KeyModifiers.Shift);
        host.Settle();
        await Assert.That(app.Tree.FocusedVisualId).IsEqualTo(visual);
        await Assert.That(host.Compositor.GetTextRects(visual, CommandKind.InactiveSelectRect, rects)).IsEqualTo(0);

        // No matches, none drawn.
        matches = [];
        app.Rerender();
        host.Settle();
        await Assert.That(host.Compositor.GetTextRects(visual, CommandKind.MatchRect, rects)).IsEqualTo(0);
    }

    // Each match read every glyph of its line, twice: ten thousand on one long line took over twenty seconds.
    [Test]
    public async Task ThousandsOfMatchesOnOneLongLineAreFoundBySearching()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        const int Count = 10_000;
        const string Piece = "a needle in some hay, ";
        var code = new TextEditor { Multiline = true, KeepsUndo = false };
        code.SetText(string.Concat(Enumerable.Repeat(Piece, Count)));
        TextMatch[] all = [.. Enumerable.Range(0, Count).Select(piece => new TextMatch((piece * Piece.Length) + 2, 6))];
        TextMatch[] matches = [];
        var app = new SceneApp(ui =>
            ui.TextField(code, "Code").Size(300, 100).Label("Code").Wrap(false).TextMatches(matches, current: -1));
        using var host = new HeadlessHost(
            app, new HeadlessOptions { Width = 400, Height = 220, Fonts = fonts, Render = false });
        host.Settle();
        matches = all;
        app.Rerender();
        long started = Stopwatch.GetTimestamp();
        host.Settle();
        await Assert.That(Stopwatch.GetElapsedTime(started)).IsLessThan(TimeSpan.FromSeconds(4));

        int visual = host.Find("Code", Role.TextField).VisualId;
        var rects = new Vector4[Count];
        await Assert.That(host.Compositor.GetTextRects(visual, CommandKind.MatchRect, rects)).IsEqualTo(Count);
        float width = rects[0].Z;
        await Assert.That(width).IsGreaterThan(20);
        await Assert.That(rects.All(rect => MathF.Abs(rect.Z - width) < 0.5f)).IsTrue();
        await Assert.That(rects[Count - 1].X).IsGreaterThan(rects[Count - 2].X);
    }
}
