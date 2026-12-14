using GpuCs.Desktop;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public class LongDocumentTests
{
    // An edit shapes again only the paragraphs it touched: typing a letter into one line of a thousand shapes that
    // line, and a line break typed or taken away the two lines either side of it.
    [Test]
    public async Task AnEditShapesOnlyTheParagraphsItTouched()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HarfBuzzShaper shaper = fonts.CreateShaper();
        var style = new TextStyle { Font = FontId.Regular, Size = 14, Wrap = true };
        string text = string.Join("\n", Enumerable.Range(0, 1000).Select(line => $"line {line} of the document"));
        var layout = new TextLayout();
        layout.Layout(shaper, text, style, 300);
        await Assert.That(layout.ShapedLast).IsEqualTo(1000);

        string typed = text.Insert(text.IndexOf("line 500", StringComparison.Ordinal) + 4, "s");
        layout.Layout(shaper, typed, style, 300);
        await Assert.That(layout.ShapedLast).IsEqualTo(1);

        int joined = typed.IndexOf("\nline 700", StringComparison.Ordinal);
        layout.Layout(shaper, typed.Remove(joined, 1), style, 300);
        await Assert.That(layout.ShapedLast).IsEqualTo(1);

        layout.Layout(shaper, typed, style, 300);
        await Assert.That(layout.ShapedLast).IsEqualTo(2);
    }

    // Whatever an edit does (typing, deleting across lines, a line break added or taken away, right-to-left words,
    // tabs, at the start, the end or the middle), the layout it leaves is the one the edited text lays out to afresh.
    [Test]
    public async Task AnEditedLayoutIsTheLayoutOfTheEditedText()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HarfBuzzShaper shaper = fonts.CreateShaper();
        var style = new TextStyle { Font = FontId.Regular, Size = 14, Wrap = true };
        string[] pieces = ["a", "word ", "\n", "\t", "שלום ", "longer stretch of words ", "\n\n", "."];
        var random = new Random(7);
        string text = "first line\nsecond שלום line\n\tthird, tabbed\nlast";
        var layout = new TextLayout();
        layout.Layout(shaper, text, style, 160);
        var mismatches = new List<string>();
        for (int step = 0; step < 300; step++)
        {
            int at = random.Next(text.Length + 1);
            if (random.Next(3) == 0 && text.Length > 0)
            {
                int length = Math.Min(random.Next(1, 12), text.Length - Math.Min(at, text.Length - 1));
                at = Math.Min(at, text.Length - 1);
                text = text.Remove(at, length);
            }
            else
            {
                text = text.Insert(at, pieces[random.Next(pieces.Length)]);
            }

            layout.Layout(shaper, text, style, 160);
            var fresh = new TextLayout();
            fresh.Layout(shaper, text, style, 160);
            string difference = Difference(layout, fresh);
            if (difference.Length > 0)
            {
                mismatches.Add($"step {step}: {difference}");
            }
        }

        await Assert.That(string.Join("\n", mismatches.Take(5))).IsEqualTo("");
    }

    // A long document in a field sends the lines near what's shown, not all of them, and scrolled to its end it sends
    // the lines there: what's on screen is always drawn.
    [Test]
    public async Task ALongFieldSendsTheLinesNearWhatIsShown()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        string source = string.Join("\n", Enumerable.Range(0, 3000).Select(line => $"line {line} of a long document"));
        var code = new TextEditor() { Multiline = true };
        code.SetText(source);
        var app = new SceneApp(ui =>
        {
            ui.Root.Pad(16);
            ui.TextField(code, "Code").Id(1).Size(500, 300).Label("Code").LineNumbers();
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 400, Fonts = fonts });
        host.Settle();
        int visual = host.Find("Code", Role.TextField).VisualId;
        TextLayout layout = app.Tree.GetTextLayout(visual)!;
        await Assert.That(layout.GlyphCount).IsGreaterThan(ElementTree<Msg>.BandedGlyphs);

        (int atTop, _, _) = host.Compositor.GetTextRun(visual);
        float lowestAtTop = LowestGlyph(host, visual, atTop);
        await Assert.That(atTop).IsLessThan(layout.GlyphCount / 10);
        await Assert.That(lowestAtTop).IsLessThan(layout.Height / 10);

        host.TypeInto("Code", "");
        host.Key(Keys.End, KeyModifiers.Ctrl);
        host.Settle();
        (int atEnd, _, _) = host.Compositor.GetTextRun(visual);
        await Assert.That(atEnd).IsLessThan(layout.GlyphCount / 10);
        await Assert.That(LowestGlyph(host, visual, atEnd)).IsGreaterThan(layout.Height - 100);
        await Assert.That(host.Check()).IsEmpty();
    }

    private static float LowestGlyph(HeadlessHost host, int visual, int count)
    {
        float lowest = float.MinValue;
        for (int glyph = 0; glyph < count; glyph++)
        {
            lowest = MathF.Max(lowest, host.Compositor.GetGlyphAt(visual, glyph).Y);
        }

        return lowest;
    }

    private static string Difference(TextLayout edited, TextLayout fresh)
    {
        if (edited.LineCount != fresh.LineCount || edited.GlyphCount != fresh.GlyphCount)
        {
            return $"{edited.LineCount} lines and {edited.GlyphCount} glyphs, not {fresh.LineCount} and "
                + $"{fresh.GlyphCount}";
        }

        for (int line = 0; line < fresh.LineCount; line++)
        {
            TextLine mine = edited.Lines[line], theirs = fresh.Lines[line];
            if (mine.CharStart != theirs.CharStart || mine.CharEnd != theirs.CharEnd || mine.Count != theirs.Count
                || MathF.Abs(mine.Width - theirs.Width) > 0.01f || MathF.Abs(mine.Top - theirs.Top) > 0.01f)
            {
                return $"line {line} differs";
            }
        }

        for (int glyph = 0; glyph < fresh.GlyphCount; glyph++)
        {
            LayoutGlyph mine = edited.Glyphs[glyph], theirs = fresh.Glyphs[glyph];
            if (mine.Glyph != theirs.Glyph || mine.Cluster != theirs.Cluster || mine.Level != theirs.Level
                || MathF.Abs(mine.X - theirs.X) > 0.01f || MathF.Abs(mine.Y - theirs.Y) > 0.01f)
            {
                return $"glyph {glyph} differs";
            }
        }

        return MathF.Abs(edited.MaxContentWidth - fresh.MaxContentWidth) > 0.01f ? "widest line differs" : "";
    }
}
