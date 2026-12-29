using System.Runtime.InteropServices;
using CushtyUI.Hosting;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

public class TextChangeTests
{
    // What an editor says was edited, put into the text as it was, gives the text as it is: over typing, deleting,
    // replacing, undo and redo, with any number of edits between two questions.
    [Test]
    public async Task WhatAnEditorSaysChangedMakesTheOldTextTheNew()
    {
        var random = new Random(7);
        var editor = new TextEditor("one\ntwo two\n\nthree") { Multiline = true };
        editor.ChangeSince(editor.TextVersion);
        int unknown = 0;
        int wrong = 0;
        for (int round = 0; round < 2000; round++)
        {
            string before = editor.Value;
            int version = editor.TextVersion;
            int edits = random.Next(0, 5);
            for (int edit = 0; edit < edits; edit++)
            {
                Edit(editor, random);
            }

            if (editor.ChangeSince(version) is not { } change)
            {
                unknown++;
                continue;
            }

            string made = string.Concat(
                before.AsSpan(0, change.Start),
                editor.Text[change.Start..change.End],
                before.AsSpan(change.OldEnd));
            wrong += made == editor.Value && change.Moved == editor.Length - before.Length ? 0 : 1;
        }

        await Assert.That((unknown, wrong)).IsEqualTo((0, 0));
        await Assert.That(editor.LineBreaks).IsEqualTo(editor.Value.Count(character => character == '\n'));
    }

    // Two that read a text at different times each hear of all that changed since they read it; a text set whole, or
    // one read too long ago, is to be read again.
    [Test]
    public async Task EachReaderHearsWhatChangedSinceItRead()
    {
        var editor = new TextEditor("0123456789");
        int first = editor.TextVersion;
        editor.ChangeSince(first);
        editor.Select(8, 9);
        editor.Insert("abc");
        int second = editor.TextVersion;
        await Assert.That(editor.ChangeSince(first)).IsEqualTo(new TextChange(8, 11, 9));

        editor.Select(2, 3);
        editor.DeleteBackward();
        await Assert.That(editor.ChangeSince(second)).IsEqualTo(new TextChange(2, 2, 3));
        await Assert.That(editor.ChangeSince(first)).IsEqualTo(new TextChange(2, 10, 9));

        for (int edit = 0; edit < 6; edit++)
        {
            editor.Insert("x");
            editor.ChangeSince(editor.TextVersion);
        }

        await Assert.That(editor.ChangeSince(first)).IsNull();
        int last = editor.TextVersion;
        editor.SetText("new");
        await Assert.That(editor.ChangeSince(last)).IsNull();
    }

    // Runs replaced here and there, those after moved, are what the same edits make of a plain list.
    [Test]
    public async Task ARunListEditedAnywhereIsWhatAPlainListWouldBe()
    {
        var random = new Random(11);
        var runs = new StyledRunList();
        var plain = new List<StyledRun>();
        int wrong = 0;
        for (int round = 0; round < 1000; round++)
        {
            if (round % 400 == 399)
            {
                runs.Clear();
                plain.Clear();
            }

            int first = random.Next(plain.Count + 1);
            int end = Math.Min(plain.Count, first + random.Next(4));
            int start = first == 0 ? 0 : plain[first - 1].Start + 1;
            int oldStart = end == plain.Count ? start : plain[end].Start;
            IEnumerable<int> places = Enumerable.Range(start, random.Next(6));
            StyledRun[] added = [.. places.Select(place => new StyledRun(place, 1, round))];
            int moved = start + added.Length - oldStart + random.Next(3);
            runs.Replace(first, end, added, moved);
            plain.RemoveRange(first, end - first);
            plain.InsertRange(first, added);
            foreach (ref StyledRun later in CollectionsMarshal.AsSpan(plain)[(first + added.Length)..])
            {
                later = later with { Start = later.Start + moved };
            }

            int sought = random.Next(plain.Count + 5);
            int found = plain.FindIndex(run => run.Start >= sought);
            bool same = runs.SequenceEqual(plain) && runs.FirstFrom(sought) == (found < 0 ? plain.Count : found);
            wrong += same ? 0 : 1;
        }

        await Assert.That(wrong).IsEqualTo(0);
    }

    // A long unwrapped text that follows its editor's edits has the lines, the sizes and the glyphs of the same text
    // laid out from nothing.
    [Test, NotInParallel("fonts")] // it asks what needs a new layout, as a font change does
    public async Task ALongTextFollowingItsEditorIsLaidOutAsTheWholeTextIs()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
        var style = new TextStyle { Font = FontId.Monospace, Size = 13 };
        var random = new Random(3);
        IEnumerable<string> lines = Enumerable.Range(0, 2200)
            .Select(line => $"    int value{line} = {line * 37};\t// x");
        var editor = new TextEditor(string.Join("\n", lines)) { Multiline = true };
        var followed = new TextLayout();
        followed.Layout(shaper, editor, style, 0);
        for (int round = 0; round < 12; round++)
        {
            for (int edit = 0; edit <= round % 4; edit++)
            {
                Edit(editor, random);
            }

            int line = random.Next(followed.LineCount - 20);
            followed.LineGlyphs(line, line + 20); // some lines take their real width, as those on screen do
            followed.Layout(shaper, editor, style, 0);
            await Assert.That(followed.NeedsLayout(editor, style, 0)).IsFalse();

            var whole = new TextLayout();
            whole.Layout(shaper, editor.Text, style, 0);
            await Assert.That(followed.Text.SequenceEqual(whole.Text)).IsTrue();
            if (round % 4 == 3)
            {
                await Assert.That(Described(followed)).IsEqualTo(Described(whole));
            }
        }
    }

    // A field given an edited run list colours the new text by it, and one given a plain list after it by that.
    [Test]
    public async Task AFieldTakesItsColoursFromTheRunListAsItIsNow()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var editor = new TextEditor("abc def");
        var list = new StyledRunList();
        list.Replace(0, 0, [new StyledRun(0, 3, 0), new StyledRun(4, 3, 1)]);
        IReadOnlyList<StyledRun> given = list;
        ColorF[] looks = [ColorF.FromRgb(0xC0_30_30), ColorF.FromRgb(0x20_60_D0)];
        var app = new SceneApp(ui => ui.TextField(editor, "Code").Id(1).Size(300, 40).Label("Code")
            .TextColors(given, looks));
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 100, Fonts = fonts });
        await Assert.That(Inks(host, app)).IsEqualTo((3, 3));

        editor.MoveTo(0);
        editor.Insert("xy");
        list.Replace(0, 1, [new StyledRun(0, 5, 0)], moved: 2);
        await Assert.That(Inks(host, app)).IsEqualTo((5, 3));

        given = [new StyledRun(0, 1, 1)];
        await Assert.That(Inks(host, app)).IsEqualTo((0, 1));
        given = list;
        await Assert.That(Inks(host, app)).IsEqualTo((5, 3));
    }

    private static (int Red, int Blue) Inks(HeadlessHost host, SceneApp app)
    {
        app.Rerender();
        host.Settle();
        int visual = host.Find("Code", Role.TextField).VisualId;
        (int glyphs, _, _) = host.Compositor.GetTextRun(visual);
        var inks = Enumerable.Range(0, glyphs).Select(glyph => host.Compositor.GetGlyphInk(visual, glyph)).ToList();
        return (inks.Count(ink => ink == 0xC03030), inks.Count(ink => ink == 0x2060D0));
    }

    private static string Described(TextLayout layout)
    {
        layout.LineGlyphs(0, layout.LineCount); // every line its real width, and read below without shaping again
        var described = new List<string>();
        for (int line = 0; line < layout.LineCount; line++)
        {
            int glyphs = 0;
            float last = 0;
            foreach (LayoutGlyph glyph in layout.LineGlyphs(line, line + 1))
            {
                glyphs = HashCode.Combine(glyphs, glyph.Cluster);
                last = glyph.X;
            }

            described.Add($"{layout.Lines[line].CharStart} {layout.Lines[line].Top:F2} {glyphs} {last:F2}");
        }

        described.Add($"{layout.Width:F2} {layout.Height:F2}");
        return string.Join('\n', described);
    }

    private static void Edit(TextEditor editor, Random random)
    {
        editor.MoveTo(random.Next(editor.Length + 1));
        switch (random.Next(8))
        {
            case 0:
                editor.DeleteBackward();
                break;
            case 1:
                editor.DeleteForward(word: true);
                break;
            case 2:
                editor.Undo();
                break;
            case 3:
                editor.Redo();
                break;
            case 4:
                editor.Select(editor.Caret, Math.Min(editor.Length, editor.Caret + random.Next(12)));
                editor.Insert("in\nstead");
                break;
            case 5:
                editor.Insert("\n");
                break;
            default:
                editor.Insert("two");
                break;
        }
    }
}
