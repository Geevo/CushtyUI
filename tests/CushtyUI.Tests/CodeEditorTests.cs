using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Hosting;
using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI.Tests;

public class CodeEditorTests
{
    [Test]
    [NotInParallel]
    public async Task ReloadingWindowsTextNeedsNoSecondCopy()
    {
        string source = string.Concat(Enumerable.Repeat("one\r\ntwo\rthree\n\r\r\n", 5000));
        var code = new CodeEditorState(source);
        code.Editor.Insert("discard");
        long allocated;
        using (NoGc.Region())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            code.SetText(source);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        await Assert.That(allocated).IsLessThan(4096L);
        await Assert.That(code.Text.ToString()).IsEqualTo(source.Replace("\r\n", "\n").Replace('\r', '\n'));
        await Assert.That(code.Editor.CanUndo).IsFalse();
        await Assert.That(code.Editor.Caret).IsEqualTo(0);
    }

    [Test]
    [NotInParallel] // allocation counters
    public async Task ScrollingALongFileAllocatesNothing()
    {
        IEnumerable<string> lines = Enumerable.Range(0, 5000)
            .Select(line => $"    int value{line:0000} = Compute({line:0000}); // the \"value\"");
        using var bench = new Bench("|" + string.Join("\n", lines));
        Scroll(turns: 100);
        long before = bench.Host.AllocatedBytes;
        int frames = bench.Host.FramesRendered;
        Scroll(turns: 200);
        long allocated = bench.Host.AllocatedBytes - before;
        await Assert.That(bench.Host.FramesRendered).IsGreaterThan(frames);
        await Assert.That(bench.Host.Snapshot.TryGetScrollOffset(bench.Visual, out Vector2 offset)).IsTrue();
        await Assert.That(offset.Y).IsGreaterThan(10_000f);
        await Allocations.AssertNone(allocated);

        void Scroll(int turns)
        {
            for (int turn = 0; turn < turns; turn++)
            {
                bench.Host.Wheel(200, 120, 0, 120);
                bench.Host.Advance(1.0 / 60);
            }
        }
    }

    // Going to a field by name pressed Tab until it had the focus: an editor before it kept each Tab as an indent, so
    // the field was never reached and the text was left full of them.
    [Test]
    public async Task AFieldIsReachedByNameFromAnEditorThatKeepsTab()
    {
        using var bench = new Bench("one|");
        bench.Host.TypeInto("Other", "two");
        await Assert.That(bench.Other.Text.ToString()).IsEqualTo("two");
        await Assert.That(bench.Shown).IsEqualTo("one|");
        bench.Host.Focus("Code"); // from the field round to the editor
        bench.Host.Focus("Other");
        await Assert.That(bench.Shown).IsEqualTo("one|");
    }

    [Test]
    public async Task AFieldIsReachedByNameFromAListInRichText()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        RichTextState body = RichTextState.FromMarkdown("- one\n- two");
        var name = new TextEditor();
        var app = new SceneApp(ui =>
        {
            ui.RichTextEditor(body, Msg.Inner).Id(1).Size(300, 120).Label("Body");
            ui.TextField(name).Id(2).Width(200).Label("Name");
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        host.Focus("Body");
        host.Key(Keys.Down);
        string before = body.ToMarkdown();
        host.TypeInto("Name", "two");
        await Assert.That(name.Text.ToString()).IsEqualTo("two");
        await Assert.That(body.ToMarkdown()).IsEqualTo(before);
    }

    // The editor alone in a window, with the focus. In a text, | is the caret, and with a second one the selection
    // goes from the first to it.
    private sealed class Bench : IDisposable
    {
        private readonly FontLibrary _fonts = Headless.BundledFonts();
        public readonly CodeEditorState Code;
        public readonly TextEditor Other = new();
        public readonly SceneApp App;
        public readonly HeadlessHost Host;
        public int Changes;

        public Bench(string marked, string language = "cs", bool readOnly = false, string? placeholder = null)
        {
            Code = new CodeEditorState(marked.Replace("|", ""), language);
            App = new SceneApp(
                ui =>
                {
                    ui.Root.Pad(16).Gap(8);
                    ui.CodeEditor(Code, Msg.Inner, placeholder)
                        .Id(1)
                        .Size(420, 220)
                        .Label("Code")
                        .ReadOnly(readOnly);
                    ui.Text($"Line {Code.Line}, column {Code.Column}");
                    ui.TextField(Other).Id(2).Width(200).Label("Other");
                },
                _ => Changes++);
            Host = new HeadlessHost(App, new HeadlessOptions { Width = 460, Height = 320, Fonts = _fonts });
            Host.Settle();
            Host.Key(Keys.Tab);
            Place(marked);
        }

        public string Shown
        {
            get
            {
                string text = Code.Text.ToString();
                TextEditor editor = Code.Editor;
                text = text.Insert(editor.SelectionEnd, "|");
                return editor.HasSelection ? text.Insert(editor.SelectionStart, "|") : text;
            }
        }

        // Where the two brackets lit are.
        public (int First, int Second) Lit => (Code.Brackets[0].Start, Code.Brackets[1].Start);

        public int Visual => Host.Find("Code", Role.TextField).VisualId;

        public void Place(string marked)
        {
            int first = marked.IndexOf('|');
            int second = marked.IndexOf('|', first + 1);
            Code.Editor.Select(first, second < 0 ? first : second - 1);
            App.Rerender();
            Host.Settle();
        }

        public string After(int key, KeyModifiers modifiers = KeyModifiers.None)
        {
            Host.Key(key, modifiers);
            Host.Settle();
            return Shown;
        }

        public string Typed(string text)
        {
            foreach (char letter in text)
            {
                Host.Type(letter.ToString());
            }

            Host.Settle();
            return Shown;
        }

        public void Dispose()
        {
            Host.Dispose();
            _fonts.Dispose();
        }
    }

    [Test]
    [Arguments("    a();|", "cs", "    a();\n    |")]
    [Arguments("if (x) {|", "cs", "if (x) {\n    |")]
    [Arguments("  if (x) {|}", "cs", "  if (x) {\n      |\n  }")]
    [Arguments("  |  a", "cs", "  \n  |  a")]
    [Arguments("// a {|", "cs", "// a {\n|")]
    [Arguments("def f():|", "python", "def f():\n    |")]
    [Arguments("case 1:|", "cs", "case 1:\n|")]
    [Arguments("\ta|", "cs", "\ta\n\t|")]
    public async Task EnterKeepsTheIndentAndGoesInAfterWhatOpensABlock(string from, string language, string to)
    {
        using var bench = new Bench(from, language);
        await Assert.That(bench.After(Keys.Enter)).IsEqualTo(to);
        await Assert.That(bench.Changes).IsEqualTo(1);
        await Assert.That(bench.After('z', KeyModifiers.Ctrl)).IsEqualTo(from);
    }

    [Test]
    [Arguments("ab|c", KeyModifiers.None, "ab  |c")]
    [Arguments("|a\n\nb|", KeyModifiers.None, "|    a\n\n    b|")]
    [Arguments("    a|\n  b", KeyModifiers.Shift, "a|\n  b")]
    [Arguments("|    a\n  b\n|c", KeyModifiers.Shift, "|a\nb\n|c")]
    [Arguments("a|", KeyModifiers.Shift, "a|")]
    public async Task TabIndentsAndShiftTabTakesItOff(string from, KeyModifiers modifiers, string to)
    {
        using var bench = new Bench(from);
        await Assert.That(bench.After(Keys.Tab, modifiers)).IsEqualTo(to);
        await Assert.That(bench.App.Tree.FocusedVisualId).IsEqualTo(bench.Visual);
        await Assert.That(bench.Changes).IsEqualTo(from == to ? 0 : 1);
    }

    [Test]
    public async Task ControlMLetsTabLeaveTheEditor()
    {
        using var bench = new Bench("a|");
        KeyModifiers toggle = KeyChord.MacStyle ? KeyModifiers.Ctrl | KeyModifiers.Shift : KeyModifiers.Ctrl;
        bench.After('m', toggle);
        await Assert.That(bench.After(Keys.Tab)).IsEqualTo("a|");
        await Assert.That(bench.App.Tree.FocusedVisualId).IsNotEqualTo(bench.Visual);
        await Assert.That(bench.Changes).IsEqualTo(0);
    }

    [Test]
    [Arguments("|a\n\n  b|", "cs", "|// a\n\n//   b|")]
    [Arguments("|  // a\n//b|", "cs", "|  a\nb|")]
    [Arguments("a|", "python", "# a|")]
    [Arguments("  |", "cs", "  // |")]
    [Arguments("a|", "json", "a|")]
    public async Task ControlSlashCommentsLinesOutAndBackIn(string from, string language, string to)
    {
        using var bench = new Bench(from, language);
        await Assert.That(bench.After('/', KeyModifiers.Ctrl)).IsEqualTo(to);
    }

    [Test]
    [Arguments("a\nb|b\nc", Keys.Up, KeyModifiers.Alt, "b|b\na\nc")]
    [Arguments("a\n|b\nc|\nd", Keys.Down, KeyModifiers.Alt, "a\nd\n|b\nc|")]
    [Arguments("a|\nb", Keys.Up, KeyModifiers.Alt, "a|\nb")]
    [Arguments("a\nb|", Keys.Down, KeyModifiers.Alt, "a\nb|")]
    [Arguments("a|\nb", Keys.Down, KeyModifiers.Alt | KeyModifiers.Shift, "a\na|\nb")]
    [Arguments("a|\nb", Keys.Up, KeyModifiers.Alt | KeyModifiers.Shift, "a|\na\nb")]
    [Arguments("a\nb|\nc", 'k', KeyModifiers.Ctrl | KeyModifiers.Shift, "a\n|c")]
    [Arguments("a\nb|", 'k', KeyModifiers.Ctrl | KeyModifiers.Shift, "|a")]
    [Arguments("a|", ']', KeyModifiers.Ctrl, "    a|")]
    [Arguments("    a|", '[', KeyModifiers.Ctrl, "a|")]
    public async Task LineCommandsMoveCopyAndDeleteWholeLinesAsOneUndo(
        string from, int key, KeyModifiers modifiers, string to)
    {
        using var bench = new Bench(from);
        await Assert.That(bench.After(key, modifiers)).IsEqualTo(to);
        if (from != to)
        {
            await Assert.That(bench.After('z', KeyModifiers.Ctrl)).IsEqualTo(from);
            await Assert.That(bench.After('y', KeyModifiers.Ctrl)).IsEqualTo(to);
        }
    }

    [Test]
    [Arguments("f|", "(", "f(|)")]
    [Arguments("f|", "()", "f()|")]
    [Arguments("f|", "(\"a\")", "f(\"a\")|")]
    [Arguments("|a", "(", "(|a")]
    [Arguments("don|", "'", "don'|")]
    [Arguments("// a |", "(", "// a (|")]
    [Arguments("a |b| c", "(", "a (|b|) c")]
    [Arguments("a |b| c", "\"", "a \"|b|\" c")]
    [Arguments("{\n    a\n        |", "}", "{\n    a\n}|")]
    [Arguments("a)|)", ")", "a))|)")]
    public async Task BracketsAndQuotesCloseAsTheyAreOpened(string from, string typed, string to)
    {
        using var bench = new Bench(from);
        await Assert.That(bench.Typed(typed)).IsEqualTo(to);
    }

    [Test]
    public async Task BackspaceTakesAnEmptyPairAndAWholeIndent()
    {
        using var bench = new Bench("|");
        bench.Typed("([");
        await Assert.That(bench.After(Keys.Backspace)).IsEqualTo("(|)");
        await Assert.That(bench.After(Keys.Backspace)).IsEqualTo("|");

        using var indented = new Bench("      |a");
        await Assert.That(indented.After(Keys.Backspace)).IsEqualTo("    |a");
        await Assert.That(indented.After(Keys.Backspace)).IsEqualTo("|a");
    }

    [Test]
    public async Task BracketsAreLeftAloneWhenTurnedOff()
    {
        using var bench = new Bench("f|");
        bench.Code.ClosesBrackets = false;
        await Assert.That(bench.Typed("(")).IsEqualTo("f(|");
    }

    [Test]
    public async Task ALineAndColumnOnThePageFollowTheCaret()
    {
        using var bench = new Bench("|a\nb");
        bench.After(Keys.Down);
        await Assert.That(bench.Host.Dump()).Contains("Line 2, column 1");
        bench.After(Keys.End);
        await Assert.That(bench.Host.Dump()).Contains("Line 2, column 2");
    }

    // The caret moved with no edit: nothing told a control of it, so what it showed of the caret stayed behind.
    [Test]
    public async Task TheBracketMatchingTheOneAtTheCaretIsLitAsTheCaretMoves()
    {
        using var bench = new Bench("|a(\")\", [b])");
        var rects = new Vector4[8];
        await Assert.That(bench.Host.Compositor.GetTextRects(bench.Visual, CommandKind.MatchRect, rects)).IsEqualTo(0);

        bench.After(Keys.Right);
        await Assert.That(bench.Host.Compositor.GetTextRects(bench.Visual, CommandKind.MatchRect, rects)).IsEqualTo(2);
        await Assert.That(bench.Lit).IsEqualTo((1, 10));

        bench.After(Keys.End);
        await Assert.That(bench.Lit).IsEqualTo((1, 10));
        bench.After(Keys.Left);
        bench.After(Keys.Left);
        await Assert.That(bench.Lit).IsEqualTo((7, 9));

        // Elsewhere, no caret and no brackets.
        bench.Host.Click("Other", Role.TextField);
        bench.Host.Settle();
        await Assert.That(bench.Host.Compositor.GetTextRects(bench.Visual, CommandKind.MatchRect, rects)).IsEqualTo(0);
        await Assert.That(bench.Host.Check()).IsEmpty();
    }

    [Test]
    public async Task AReadOnlyEditorChangesNothingAndTabLeavesIt()
    {
        using var bench = new Bench("    a(|)\nb", readOnly: true);
        bench.Typed("(\"");
        bench.After(Keys.Enter);
        bench.After(Keys.Up, KeyModifiers.Alt);
        bench.After('/', KeyModifiers.Ctrl);
        await Assert.That(bench.Shown).IsEqualTo("    a(|)\nb");
        await Assert.That(bench.Code.IndentLines()).IsFalse();
        await Assert.That(bench.Code.DeleteLines()).IsFalse();
        bench.After(Keys.Tab);
        await Assert.That(bench.App.Tree.FocusedVisualId).IsNotEqualTo(bench.Visual);
        await Assert.That(bench.Changes).IsEqualTo(0);
    }

    // Grown in a window it was as tall as its text, so a long file ran out of view and was drawn whole each key.
    // A hint in the field's place, not text of its own: the caret stays at the start, and it goes at the first letter.
    [Test]
    public async Task AnEmptyEditorShowsItsPlaceholder()
    {
        using var bench = new Bench("|", "markdown", placeholder: "Start writing Markdown");
        SemanticNode editor = bench.Host.Find("Code", Role.TextField);
        await Assert.That(editor.State.HasFlag(SemanticState.Placeholder)).IsTrue();
        await Assert.That(bench.Code.Text.Length).IsEqualTo(0);

        await Assert.That(bench.Typed("a")).IsEqualTo("a|");
        editor = bench.Host.Find("Code", Role.TextField);
        await Assert.That(editor.State.HasFlag(SemanticState.Placeholder)).IsFalse();

        await Assert.That(bench.After(Keys.Backspace)).IsEqualTo("|");
        editor = bench.Host.Find("Code", Role.TextField);
        await Assert.That(editor.State.HasFlag(SemanticState.Placeholder)).IsTrue();
    }

    [Test]
    public async Task ALongFileScrollsInTheRoomThereIs()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var code = new CodeEditorState(string.Concat(Enumerable.Repeat("int a;\n", 500)), "cs");
        var app = new SceneApp(ui => ui.CodeEditor(code, Msg.Inner).Id(1).Grow().Label("Code"));
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        await Assert.That(host.Find("Code", Role.TextField).Bounds.Height).IsEqualTo(300);
    }

    [Test]
    public async Task OpeningATextNormalizesItsLinesAndSaysWhereTheCaretIs()
    {
        var code = new CodeEditorState("a\r\nbc\r\n", "cs");
        await Assert.That(code.Text.ToString()).IsEqualTo("a\nbc\n");
        await Assert.That((code.Line, code.Column)).IsEqualTo((1, 1));
        code.Editor.MoveTo(4);
        await Assert.That((code.Line, code.Column)).IsEqualTo((2, 3));
        await Assert.That(code.Editor.CanUndo).IsFalse();
    }

    [Test]
    public async Task AReplaceIsOneUndoAndKeepsToTheLimits()
    {
        var editor = new TextEditor { Multiline = true };
        editor.SetText("one two");
        editor.Select(4, 7);
        await Assert.That(editor.Replace(0, 3, "three", 0, 5)).IsTrue();
        await Assert.That((editor.Text.ToString(), editor.Anchor, editor.Caret)).IsEqualTo(("three two", 0, 5));
        editor.Undo();
        await Assert.That((editor.Text.ToString(), editor.Anchor, editor.Caret)).IsEqualTo(("one two", 4, 7));
        editor.Redo();
        await Assert.That((editor.Text.ToString(), editor.Anchor, editor.Caret)).IsEqualTo(("three two", 0, 5));
        editor.MaxLength = 10;
        await Assert.That(editor.Replace(0, 0, "ab", 0, 0)).IsFalse();
        await Assert.That(editor.Text.ToString()).IsEqualTo("three two");
    }

    [Test]
    [Arguments("cs", "a /* b\n\nc */ d\n", 9, CodeToken.Comment)]
    [Arguments("cs", "\"\"\"\nC:\\\"\"\" + 1", 4, CodeToken.String)]
    [Arguments("cs", "\"\"\"\nC:\\\"\"\" + 1", 13, CodeToken.Number)]
    [Arguments("ts", "`a\nb` + 1", 3, CodeToken.String)]
    [Arguments("ts", "`a\nb` + 1", 8, CodeToken.Number)]
    [Arguments("python", "'''a\nb''' + 1", 5, CodeToken.String)]
    [Arguments("md", "src/*\n# a", 6, CodeToken.Constant)]
    [Arguments("cs", "\"/*\"\n1", 5, CodeToken.Number)]
    public async Task ACommentOrStringOfSeveralLinesIsColouredToItsEnd(
        string language, string text, int at, CodeToken token)
    {
        var editor = new TextEditor { Multiline = true };
        editor.SetText(text);
        var highlighter = new CodeHighlighter();
        highlighter.Update(editor, language);
        await Assert.That(highlighter.TokenAt(at)).IsEqualTo(token);
    }

    // Each character of `kinds` is what the one above it is: a word that a language would keep for itself is plain.
    [Test]
    [Arguments("# Use it as is", "CCCCCCCCCCCCCC")]
    [Arguments("#hashtag for you", "................")]
    [Arguments("write it as you type", "....................")]
    [Arguments("don't `return` it", "......SSSSSSSS...")]
    [Arguments("a **bold** and *it* 2 * 3", "..TTTTTTTT.....TTTT......")]
    [Arguments("a_file_name _so_", "............TTTT")]
    [Arguments("- [x] done", "OOOOO.....")]
    [Arguments("12. an *item*", "OOO....TTTTTT")]
    [Arguments("> quoted", "O.......")]
    [Arguments("see [this](a.md).", "....FFFFFFSSSSSS.")]
    [Arguments("a <!-- if --> b", "..MMMMMMMMMMM..")]
    [Arguments(@"\*not\* it", "..........")]
    [Arguments("```like this``` if", "SSSSSSSSSSSSSSS...")]
    [Arguments("```cs\nif *a*\n\n``` x\n```\nif", "SSSSS.SSSSSS..SSSSS.SSS...")]
    [Arguments("~~~\n```\n~~~\n*a*", "SSS.SSS.SSS.TTT")]
    public async Task MarkdownIsColouredAsMarkdownNotAsCode(string text, string kinds)
    {
        var editor = new TextEditor { Multiline = true };
        editor.SetText(text);
        var highlighter = new CodeHighlighter();
        highlighter.Update(editor, "md");
        string read = string.Concat(text.Select((_, at) => highlighter.TokenAt(at) switch
        {
            CodeToken.Constant => 'C',
            CodeToken.String => 'S',
            CodeToken.Type => 'T',
            CodeToken.Operator => 'O',
            CodeToken.Function => 'F',
            CodeToken.Comment => 'M',
            CodeToken.Plain => '.',
            _ => '?',
        }));
        await Assert.That(read).IsEqualTo(kinds);
    }

    // The colours after any run of edits are those of the text read afresh.
    [Test]
    public async Task EditsLeaveTheColoursAFreshReadGives()
    {
        string[] pieces =
        [
            "/*", "*/", "\n", "\"", "\"\"\"", "`", "// a", " x = 1;", "f(", ")", "\\", "\n\n", "'",
            "\n```\n", "~~~", "# ",
        ];
        foreach (string language in (string[])["cs", "ts", "python", "json", "md"])
        {
            var random = new Random(71);
            var editor = new TextEditor { Multiline = true };
            var kept = new CodeHighlighter();
            for (int step = 0; step < 3000; step++)
            {
                int start = random.Next(editor.Text.Length + 1);
                int length = random.Next(4) == 0 ? Math.Min(random.Next(20), editor.Text.Length - start) : 0;
                string piece = random.Next(4) == 0 ? "" : pieces[random.Next(pieces.Length)];
                editor.Replace(start, length, piece, start, start);
                if (random.Next(3) == 0)
                {
                    continue; // several edits between two reads
                }

                kept.Update(editor, language);
                var fresh = new CodeHighlighter();
                fresh.Update(editor, language);
                if (!kept.Runs.SequenceEqual(fresh.Runs))
                {
                    Assert.Fail($"{language}, step {step}: {editor.Text}");
                }
            }
        }

        await Assert.That(pieces).IsNotEmpty();
    }

    // A long file's runs are put in a few thousand at a time: each repeat of a piece is coloured as the piece alone is.
    [Test]
    [Arguments("cs", "/* a\nb */ int x = 1; // c\nvar s = $\"\"\"\n1\n\"\"\"; f(2);\n")]
    [Arguments("json", "{ \"name\": \"a\\\"b\", \"n\": -1.5e3, \"on\": true },\n")]
    [Arguments("ts", "const t = `a\n1 ${b}`; /* 2\n*/ g('x');\n")]
    public async Task ALongFileIsColouredThroughoutAsAShortOneIs(string language, string piece)
    {
        const int Repeats = 3000;
        var editor = new TextEditor { Multiline = true };
        editor.SetText(piece);
        var one = new CodeHighlighter();
        one.Update(editor, language);
        StyledRun[] runs = [.. one.Runs];

        editor.SetText(string.Concat(Enumerable.Repeat(piece, Repeats)));
        var all = new CodeHighlighter();
        all.Update(editor, language);
        IEnumerable<StyledRun> expected = Enumerable.Range(0, Repeats)
            .SelectMany(repeat => runs.Select(run => run with { Start = run.Start + (repeat * piece.Length) }));
        await Assert.That(all.Runs.Count).IsGreaterThan(8192);
        await Assert.That(all.Runs.SequenceEqual(expected)).IsTrue();
    }

    [Test]
    public async Task ALetterTypedReadsOnlyItsLineAgain()
    {
        var editor = new TextEditor { Multiline = true };
        editor.SetText(string.Concat(Enumerable.Repeat("int a = 1;\n", 5000)));
        var highlighter = new CodeHighlighter();
        highlighter.Update(editor, "cs");
        await Assert.That(highlighter.LinesRead).IsEqualTo(5001);
        editor.MoveTo(27_503);
        editor.Insert("x");
        highlighter.Update(editor, "cs");
        await Assert.That(highlighter.LinesRead).IsEqualTo(1);
    }
}
