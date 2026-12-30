using System.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Diagnostics;
using CushtyUI.Platform;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

public class LongDocumentTests
{
    // Selecting all of a long unwrapped file drew the selection on every line of it, laying out those before each line
    // again: 29 s for 5,000 lines. It's drawn on the lines sent, and on the others as they're scrolled to.
    [Test]
    public async Task SelectingAllOfALongFileDrawsItWhereItIsShown()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        string text = string.Join("\n", Enumerable.Range(0, 5000).Select(line => $"        var value{line} = {line};"));
        var editor = new TextEditor(text) { Multiline = true };
        var app = new SceneApp(ui => ui.TextField(editor).Id(1).Size(400, 300).Wrap(false).Label("Code"));
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        editor.MoveTo(0);
        host.Key(Keys.Tab);
        host.Settle();
        RgbaImage plain = host.Capture();
        long started = Stopwatch.GetTimestamp();
        host.Key('a', KeyModifiers.Ctrl);
        host.Settle();
        await Assert.That(Stopwatch.GetElapsedTime(started).TotalSeconds).IsLessThan(5);

        // The caret went to the end, and the view with it; then far up again, past the lines sent there.
        await Assert.That(SelectedRows(host.Capture(), plain)).IsGreaterThan(200);
        for (int turn = 0; turn < 20; turn++)
        {
            host.Wheel(200, 150, 0, 10);
            host.Settle();
        }

        await Assert.That(SelectedRows(host.Capture(), plain)).IsGreaterThan(270);
    }

    // How many rows of pixels show the selection in the lines' indent, where no letter is.
    private static int SelectedRows(RgbaImage shown, RgbaImage plain)
    {
        int rows = 0;
        for (int y = 0; y < shown.Height; y++)
        {
            int at = ((y * shown.Width) + 20) * 4;
            rows += shown.Pixels.AsSpan(at, 3).SequenceEqual(plain.Pixels.AsSpan(at, 3)) ? 0 : 1;
        }

        return rows;
    }

    // An edit shapes again only the paragraphs it touched: typing a letter into one line of a thousand shapes that
    // line, and a line break typed or taken away the two lines either side of it.
    [Test]
    public async Task AnEditShapesOnlyTheParagraphsItTouched()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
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

    // A long document keeps its placed glyphs only for the lines read, as a field reads what it draws: laying out
    // 20,000 lines and reading forty of them costs the shaped glyphs and little more, and the forty read are the
    // glyphs the whole layout gives them.
    [Test]
    [NotInParallel] // allocation counters
    public async Task ALongDocumentPlacesOnlyTheLinesRead()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
        // Wrapped with no width to wrap at and in no editor: laid out whole, not lazily as unwrapped code is.
        var style = new TextStyle { Font = FontId.Monospace, Size = 13, Wrap = true };
        IEnumerable<string> lines = Enumerable.Range(0, 20_000)
            .Select(line => $"    int value{line} = Compute({line});");
        string text = string.Join("\n", lines);
        var layout = new TextLayout();
        layout.Layout(shaper, "warm", style, 0);
        long before = GC.GetAllocatedBytesForCurrentThread();
        layout.Layout(shaper, text, style, 0);
        LayoutGlyph[] read = layout.LineGlyphs(10_000, 10_040).ToArray();
        long perGlyph = (GC.GetAllocatedBytesForCurrentThread() - before) / layout.GlyphCount;

        LayoutGlyph[] whole = layout.Glyphs.Slice(layout.Lines[10_000].Start, read.Length).ToArray();
        await Assert.That(perGlyph).IsLessThan(40);
        await Assert.That(read.SequenceEqual(whole)).IsTrue();
    }

    // A long unwrapped text (a source file) is shaped only where it's read: laying it out shapes nothing, reading a
    // line shapes that line, and whatever edits and reads come between, the layout it gives once read whole is the
    // one the text lays out to whole: tabs, CRLFs, right-to-left words, emoji and CJK from fallback fonts included.
    [Test]
    [Arguments(0f)]
    [Arguments(1.4f)]
    public async Task ALongFileLaidOutLazilyIsTheFileLaidOutWhole(float lineHeight)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
        var style = new TextStyle { Font = FontId.Monospace, Size = 13, Wrap = false, LineHeight = lineHeight };
        TextStyle whole = style with { Wrap = true };
        string[] pieces = ["a", "word ", "\n", "\t", "שלום ", "\r\n", "😀", "中文", "\n\n", "  ", "x\ty"];
        var random = new Random(11);
        string text = string.Join("\n", Enumerable.Range(0, 3000).Select(line => $"    line {line}\tof the file;"));
        var layout = new TextLayout();
        layout.Layout(shaper, text, style, 0);
        await Assert.That(layout.ShapedLast).IsEqualTo(0);
        layout.CaretX(layout.Lines[1500].CharStart, 1500);
        await Assert.That(layout.ShapedLast).IsEqualTo(1);

        var mismatches = new List<string>();
        for (int step = 0; step < 400; step++)
        {
            int at = random.Next(text.Length + 1);
            if (random.Next(3) == 0)
            {
                at = Math.Min(at, text.Length - 1);
                text = text.Remove(at, Math.Min(random.Next(1, 12), text.Length - at));
            }
            else
            {
                text = text.Insert(at, pieces[random.Next(pieces.Length)]);
            }

            layout.Layout(shaper, text, style, 0);
            int line = random.Next(layout.LineCount);
            if (random.Next(2) == 0)
            {
                layout.CaretX(layout.Lines[line].CharStart, line);
            }
            else
            {
                _ = layout.LineGlyphs(line, Math.Min(layout.LineCount, line + 40));
            }

            if (step % 25 != 24)
            {
                continue;
            }

            var fresh = new TextLayout();
            fresh.Layout(shaper, text, whole, 0);
            _ = layout.Glyphs; // read whole, every line shaped
            string difference = Difference(layout, fresh);
            if (difference.Length > 0)
            {
                mismatches.Add($"step {step}: {difference}");
            }
        }

        await Assert.That(string.Join("\n", mismatches.Take(5))).IsEqualTo("");
    }

    // A long wrapped text in an editor keeps two bytes a character of its shaped glyphs, not the 28 of each glyph: a
    // book opened in a field takes little more than its text, however far it's read.
    [Test]
    [NotInParallel] // allocation counters
    public async Task ALongWrappedTextKeepsLittleMoreThanItsCharacters()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
        var style = new TextStyle { Font = FontId.Regular, Size = 14, Wrap = true };
        IEnumerable<string> paragraphs = Enumerable.Range(0, 5000)
            .Select(paragraph => $"Paragraph {paragraph} runs on for long enough to wrap onto a second line.");
        var editor = new TextEditor(string.Join("\n", paragraphs)) { Multiline = true };
        var layout = new TextLayout();
        new TextLayout().Layout(shaper, "warm", style, 300);
        long before = GC.GetAllocatedBytesForCurrentThread();
        layout.Layout(shaper, editor, style, 300);
        _ = layout.LineGlyphs(5000, 5040);
        long perCharacter = (GC.GetAllocatedBytesForCurrentThread() - before) / editor.Text.Length;
        await Assert.That(layout.IsPacked).IsTrue();
        await Assert.That(layout.LineCount).IsGreaterThan(5000);
        await Assert.That(perCharacter).IsLessThan(16);

        // Broken at another width, nothing is shaped or made again; a letter typed shapes its paragraph.
        before = GC.GetAllocatedBytesForCurrentThread();
        layout.Rebreak(290);
        await Assert.That(GC.GetAllocatedBytesForCurrentThread() - before).IsLessThan(1000);
        editor.MoveTo(100_000);
        editor.Insert("s");
        layout.Layout(shaper, editor, style, 290);
        await Assert.That(layout.ShapedLast).IsEqualTo(1);
    }

    // Scrolled through, a long text lays out the lines read and lets go of those left behind, though each read is next
    // to the last: kept, they'd be laid out again at every read, which took longer and more memory the further it went.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    [NotInParallel] // allocation counters
    public async Task ScrollingALongTextLaysOutOnlyTheLinesRead(bool wrap)
    {
        const int Shown = 150;
        const int Step = 50;
        const int Reads = 80;
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
        var style = new TextStyle { Font = FontId.Monospace, Size = 13, Wrap = wrap };
        // Of one length, so no read needs more room than the last, and too long for the shaper's cache of short texts,
        // which grows to its limits.
        IEnumerable<string> lines = Enumerable.Range(0, 5000)
            .Select(line => $"    int value{line:0000} = Compute({line:0000}, flag);");
        var editor = new TextEditor(string.Join("\n", lines)) { Multiline = true };
        var layout = new TextLayout();
        layout.Layout(shaper, editor, style, 2000);
        _ = layout.LineGlyphs(0, Shown);
        _ = layout.LineGlyphs(Step, Step + Shown);

        int shaped = layout.ShapedLast;
        long allocated;
        using (NoGc.Region())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int read = 2; read < Reads + 2; read++)
            {
                _ = layout.LineGlyphs(read * Step, (read * Step) + Shown);
            }

            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        await Assert.That(layout.IsPacked).IsEqualTo(wrap);
        await Assert.That(layout.ShapedLast - shaped).IsEqualTo(wrap ? 0 : Reads * Shown); // packed, it isn't counted
        await Allocations.AssertNone(allocated);
    }

    // A caret's line just past the lines drawn is laid out beside them, so drawing them again lays out nothing.
    [Test]
    public async Task ALineReadBesideTheLinesDrawnKeepsThem()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
        var style = new TextStyle { Font = FontId.Monospace, Size = 13, Wrap = false };
        string text = string.Join("\n", Enumerable.Range(0, 5000).Select(line => $"    line {line} of the file;"));
        var layout = new TextLayout();
        layout.Layout(shaper, text, style, 0);
        _ = layout.LineGlyphs(1000, 1150);
        layout.CaretX(layout.Lines[1170].CharStart, 1170);
        int shaped = layout.ShapedLast;
        _ = layout.LineGlyphs(1000, 1150);
        layout.CaretX(layout.Lines[1170].CharStart, 1170);
        await Assert.That(layout.ShapedLast).IsEqualTo(shaped);
    }

    // Packed, a long wrapped text has the lines and glyphs it has laid out whole, whatever edits, reads and widths come
    // between: tabs, CRLFs, right-to-left words, emoji, CJK, combining marks and words too long for a line included.
    [Test]
    [Arguments(0f, 0f)]
    [Arguments(1.4f, 0.5f)]
    public async Task ALongWrappedTextIsTheTextLaidOutWhole(float lineHeight, float letterSpacing)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
        var style = new TextStyle
        {
            Font = FontId.Regular,
            Size = 14,
            Wrap = true,
            LineHeight = lineHeight,
            LetterSpacing = letterSpacing
        };
        string[] pieces =
        [
            "a", "word ", "\n", "\t", "שלום ", "\r\n", "😀", "中文字符", "\n\n", "   ", "x\ty", "e\u0301", "office ",
            "unbreakablylongwordthatmustbecut", "zero\u200Bwidth", "\nשלום עולם\n"
        ];
        float[] widths = [160, 90, 320, 0, 24];
        var random = new Random(5);
        IEnumerable<string> paragraphs = Enumerable.Range(0, 1800)
            .Select(paragraph => $"Paragraph {paragraph} of the text,\twhich wraps at most widths.");
        var editor = new TextEditor(string.Join("\n", paragraphs)) { Multiline = true };
        var layout = new TextLayout();
        float width = widths[0];
        layout.Layout(shaper, editor, style, width);
        var mismatches = new List<string>();
        for (int step = 0; step < 500; step++)
        {
            int at = random.Next(editor.Text.Length + 1);
            int end = random.Next(3) == 0 ? Math.Min(editor.Text.Length, at + random.Next(1, 12)) : at;
            editor.Select(at, end);
            editor.Insert(pieces[random.Next(pieces.Length)]);
            if (step % 20 == 19)
            {
                width = widths[random.Next(widths.Length)];
            }

            // An editor's edits are known to it; another text given is compared with the last.
            if (random.Next(4) == 0)
            {
                layout.Layout(shaper, editor.Text, style, width);
            }
            else
            {
                layout.Layout(shaper, editor, style, width);
            }

            int line = random.Next(layout.LineCount);
            layout.CaretX(layout.Lines[line].CharStart, line);
            if (step % 25 != 24)
            {
                continue;
            }

            layout.Rebreak(width + 40);
            var whole = new TextLayout();
            whole.Layout(shaper, editor.Text, style, width + 40);
            string difference = Difference(layout, whole);
            if (difference.Length > 0)
            {
                mismatches.Add($"step {step}, width {width + 40}: {difference}");
            }

            layout.Rebreak(width);
        }

        await Assert.That(layout.IsPacked).IsTrue();
        await Assert.That(string.Join("\n", mismatches.Take(5))).IsEqualTo("");
    }

    // A text long enough is shaped on several cores, each taking a part, and is as it is laid out whole on this one:
    // fonts found for characters the text's own lacks, widths first met in a later part and paragraphs' ends included.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ATextSharedBetweenCoresIsTheTextLaidOutWhole(bool inAThemesFonts)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper apps = fonts.CreateShaper();
        var mono = new UiFontFiles { Regular = "Fonts/NotoSansMono-Regular.ttf" };
        ITextShaper own = inAThemesFonts ? apps.WithFonts(mono) : apps;
        var shaper = new CountedShaper(own);
        var style = new TextStyle { Font = FontId.Regular, Size = 14, Wrap = true, LetterSpacing = 0.25f };
        string[] pieces =
        [
            "word ", "office ", "\t", "שלום ", "\n", "\r\n", "\n\n", "😀 ", "👩‍💻", "❤\uFE0F", "中文 ", "e\u0301",
            "→ ", "✔ "
        ];
        var random = new Random(3);
        var text = new System.Text.StringBuilder();
        while (text.Length < TextLayout.CharactersAPart * 3)
        {
            // The later the paragraph, the more kinds of character it can have.
            int kinds = 2 + (text.Length * (pieces.Length - 2) / (TextLayout.CharactersAPart * 3));
            text.Append($"Paragraph {text.Length} of the text ").Append(pieces[random.Next(kinds)]);
            text.Append(pieces[random.Next(kinds)]).Append(random.Next(4) == 0 ? "\n" : "and on ");
        }

        var editor = new TextEditor(text.ToString()) { Multiline = true };
        var shared = new TextLayout();
        shared.Layout(shaper, editor, style, 300);
        await Assert.That(shared.IsPacked).IsTrue();
        int cores = Math.Min(Environment.ProcessorCount / 2, 3);
        await Assert.That(shaper.Others).IsEqualTo(cores < 2 ? 0 : cores);

        var whole = new TextLayout();
        whole.Layout(own, editor.Text, style, 300);
        await Assert.That(shared.ShapedLast).IsEqualTo(whole.ShapedLast);
        await Assert.That(Difference(shared, whole)).IsEqualTo("");

        // Its lines are broken on several cores too, at each width it's given.
        foreach (float width in new[] { 120f, 0f, 700f, 701f })
        {
            await Assert.That(shared.Rebreak(width)).IsEqualTo(whole.Rebreak(width));
            await Assert.That(Difference(shared, whole)).IsEqualTo("");
        }
    }

    // The fonts' own shaper, counting those it's asked for to use on other threads.
    private sealed class CountedShaper(ITextShaper shaper) : ITextShaper
    {
        public int Others { get; private set; }

        public bool LastParagraphRtl => shaper.LastParagraphRtl;

        ITextShaper? ITextShaper.ForAnotherThread()
        {
            Others++;
            return shaper.ForAnotherThread();
        }

        void ITextShaper.FindFonts(ReadOnlySpan<char> text, FontId font) => shaper.FindFonts(text, font);

        public FontMetrics GetMetrics(FontId font, float size) => shaper.GetMetrics(font, size);

        public int Shape(ReadOnlySpan<char> text, FontId font, float size, ref ShapedGlyph[] glyphs) =>
            shaper.Shape(text, font, size, ref glyphs);

        public void LineBreaks(ReadOnlySpan<char> text, Span<byte> breaks) => shaper.LineBreaks(text, breaks);
    }

    // A text is packed once it's long, and not when one paragraph is most of it, as each line read shapes its whole
    // paragraph: grown, shrunk, joined into one and parted again, it's laid out as the text it is.
    [Test]
    public async Task ATextIsPackedOnlyWhileItIsLongAndInParagraphs()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
        var style = new TextStyle { Font = FontId.Regular, Size = 14, Wrap = true };
        string half = string.Concat(Enumerable.Repeat("some words of it ", 2400));
        var editor = new TextEditor(half) { Multiline = true };
        var layout = new TextLayout();
        await Assert.That(LaidOut()).IsEqualTo((false, ""));

        editor.MoveTo(half.Length);
        editor.Insert("\n" + half);
        await Assert.That(LaidOut()).IsEqualTo((true, ""));

        editor.Select(half.Length, half.Length + 1);
        editor.Insert(" ");
        await Assert.That(LaidOut()).IsEqualTo((false, ""));

        editor.MoveTo(10);
        editor.Insert("more ");
        await Assert.That(LaidOut()).IsEqualTo((false, ""));

        editor.SetText(half + "\n" + half);
        await Assert.That(LaidOut().Difference).IsEqualTo("");
        editor.SetText(half + "\n");
        await Assert.That(LaidOut()).IsEqualTo((false, ""));

        (bool Packed, string Difference) LaidOut()
        {
            layout.Layout(shaper, editor, style, 300);
            var whole = new TextLayout();
            whole.Layout(shaper, editor.Text, style, 300);
            return (layout.IsPacked, Difference(layout, whole));
        }
    }

    // Whatever an edit does (typing, deleting across lines, a line break added or taken away, right-to-left words,
    // tabs, at the start, the end or the middle), the layout it leaves is the one the edited text lays out to afresh:
    // wrapped, not wrapped (as code is), and with a line height of its own.
    [Test]
    [Arguments(true, 0f)]
    [Arguments(false, 0f)]
    [Arguments(false, 1.4f)]
    public async Task AnEditedLayoutIsTheLayoutOfTheEditedText(bool wrap, float lineHeight)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
        var style = new TextStyle { Font = FontId.Regular, Size = 14, Wrap = wrap, LineHeight = lineHeight };
        string[] pieces = ["a", "word ", "\n", "\t", "שלום ", "longer stretch of words ", "\n\n", "."];
        var random = new Random(7);
        string text = "first line\nsecond שלום line\n\tthird, tabbed\nlast";
        var layout = new TextLayout();
        layout.Layout(shaper, text, style, 160);
        var mismatches = new List<string>();
        for (int step = 0; step < 1200; step++)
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
            if (step % 4 != 3)
            {
                // Between comparisons only a line is read, as a caret is placed: what's past it is read later.
                int line = random.Next(layout.LineCount);
                layout.CaretX(layout.Lines[line].CharStart, line);
                continue;
            }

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
        await Assert.That(layout.GlyphCount).IsGreaterThan(FieldDrawing.BandedGlyphs);

        (int atTop, _, _) = host.Compositor.GetTextRun(visual);
        float lowestAtTop = LowestGlyph(host, visual, atTop);
        await Assert.That(atTop).IsLessThan(layout.GlyphCount / 10);
        await Assert.That(lowestAtTop).IsLessThan(layout.Height / 10);

        host.Focus("Code");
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

    // Equal to a hundredth of a pixel, far down a long text too: an edit's lines are stacked as a fresh layout's are.
    private static bool Close(float mine, float theirs) => MathF.Abs(mine - theirs) <= 0.01f;

    private static string Describe(TextLine line) =>
        $"[{line.CharStart}, {line.CharEnd}) glyphs {line.Start}+{line.Count} width {line.Width} top {line.Top} "
        + $"height {line.Height} baseline {line.Baseline}{(line.Rtl ? " rtl" : "")}";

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
                || mine.Start != theirs.Start || mine.Rtl != theirs.Rtl
                || !Close(mine.Width, theirs.Width) || !Close(mine.Top, theirs.Top)
                || !Close(mine.Height, theirs.Height) || !Close(mine.Baseline, theirs.Baseline))
            {
                return $"line {line} differs: {Describe(mine)}, not {Describe(theirs)}";
            }
        }

        if (!Close(edited.Width, fresh.Width) || !Close(edited.Height, fresh.Height))
        {
            return $"{edited.Width} by {edited.Height}, not {fresh.Width} by {fresh.Height}";
        }

        for (int glyph = 0; glyph < fresh.GlyphCount; glyph++)
        {
            LayoutGlyph mine = edited.Glyphs[glyph], theirs = fresh.Glyphs[glyph];
            if (mine.Glyph != theirs.Glyph || mine.Cluster != theirs.Cluster || mine.Level != theirs.Level
                || !Close(mine.X, theirs.X) || !Close(mine.Y, theirs.Y))
            {
                return $"glyph {glyph} differs";
            }
        }

        return !Close(edited.MaxContentWidth, fresh.MaxContentWidth) ? "widest line differs" : "";
    }

    private sealed class EditorApp : App<SubMsg>
    {
        public readonly TextEditor Code = new() { Multiline = true };

        public EditorApp() =>
            Code.SetText(string.Join("\n", Enumerable.Range(1, 400).Select(line => $"line {line} of the file")));

        protected override void Render() =>
            TextField(Code, id: "code", label: "Code").Size(300, 200).LineNumbers();

        public void GoTo(int line, bool centred) => ScrollToRow("code", line - 1, centred);

        public float Scrolled => ScrollOffsetOf("code").Y;

        protected override void Update(UiContext ui, SubMsg message) { }
    }

    private sealed class WrappedApp : App<SubMsg>
    {
        public readonly TextEditor Notes = new() { Multiline = true };

        public WrappedApp() => Notes.SetText(string.Join("\n", Enumerable.Range(1, 60).Select(line =>
            $"# {line}\nA paragraph long enough to wrap onto several lines of a field this narrow, number {line}.")));

        protected override void Render() =>
            TextField(Notes, id: "notes", label: "Notes", placeholder: "Write").Size(200, 160);

        public float? TopOf(int offset, string id = "notes") => LineTopOf(id, offset);

        public void ShowAtTop(int offset) => ScrollTo("notes", LineTopOf("notes", offset)!.Value);

        public float Scrolled => ScrollOffsetOf("notes").Y;

        protected override void Update(UiContext ui, SubMsg message) { }
    }

    // An outline puts a heading at the top of a wrapped text: the line it's on, and the later one a wrapped line's
    // end is on. Nothing is said of a text changed since it was laid out, nor of an id no field has.
    [Test]
    public async Task LineTopOfPutsAWrappedTextsLineAtTheTop()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new WrappedApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        TextLayout layout = app.Tree.GetTextLayout(host.Find("Notes", Role.TextField).VisualId)!;
        int heading = app.Notes.Text.IndexOf("# 30\n", StringComparison.Ordinal);
        int line = 0;
        while (layout.Lines[line].CharStart < heading)
        {
            line++;
        }

        await Assert.That(line).IsGreaterThan(2 * 29); // the paragraphs before it wrap
        await Assert.That(app.TopOf(0)).IsEqualTo(0);
        await Assert.That(app.TopOf(heading)).IsEqualTo(layout.Lines[line].Top);
        int paragraphEnd = app.Notes.Text.IndexOf("# 31\n", StringComparison.Ordinal) - 1;
        await Assert.That(app.TopOf(paragraphEnd)!.Value).IsGreaterThan(layout.Lines[line + 1].Top);

        app.ShowAtTop(heading);
        host.Settle();
        await Assert.That(app.Scrolled).IsEqualTo(layout.Lines[line].Top).Within(0.5f);

        await Assert.That(app.TopOf(0, "nothing")).IsNull();
        app.Notes.SetText("Changed");
        await Assert.That(app.TopOf(0)).IsNull();
        app.Invalidate();
        host.Settle();
        await Assert.That(app.TopOf(400)).IsEqualTo(0);
        app.Notes.SetText("");
        app.Invalidate();
        host.Settle();
        await Assert.That(app.TopOf(0)).IsEqualTo(0); // its placeholder shows
    }

    // What an input method composes at the caret is laid out with the text, and moves the lines after it.
    [Test]
    public async Task LineTopOfCountsWhatIsBeingComposed()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new WrappedApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        int heading = app.Notes.Text.IndexOf("# 2\n", StringComparison.Ordinal);
        float before = app.TopOf(heading)!.Value;

        app.Notes.Select(3, 3);
        app.Notes.SetPreedit("a phrase long enough to need a line or two of its own", 0);
        await Assert.That(app.TopOf(heading)).IsNull();
        app.Invalidate();
        host.Settle();
        await Assert.That(app.TopOf(heading)!.Value).IsGreaterThan(before);
        await Assert.That(app.TopOf(0)).IsEqualTo(0);
    }

    // An editor's Go to line scrolls its field's line into view as a list's row is: to the nearer edge from where it
    // is, or the middle, whichever lines it wraps onto and whatever height they have.
    [Test]
    public async Task ScrollToRowBringsAFieldsLineIntoView()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new EditorApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        TextLayout layout = app.Tree.GetTextLayout(host.Find("Code", Role.TextField).VisualId)!;
        TextLine line = layout.Lines[299];
        await Assert.That(line.CharStart).IsEqualTo(app.Code.Text.IndexOf("line 300 ", StringComparison.Ordinal));

        // From the top it comes up from below, to the bottom edge.
        app.GoTo(300, centred: false);
        host.Settle();
        float shown = 200 - 2 * 8;
        await Assert.That(app.Scrolled).IsGreaterThan(line.Top - shown).And.IsLessThanOrEqualTo(line.Top + 8);

        // Centred, it's in the middle.
        app.GoTo(100, centred: true);
        host.Settle();
        TextLine hundredth = layout.Lines[99];
        float middle = app.Scrolled + 100;
        await Assert.That(hundredth.Top + (hundredth.Height / 2) + 8).IsEqualTo(middle).Within(hundredth.Height);
    }
}
