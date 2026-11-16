using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>the editing model behind a text field (no layout involved).</summary>
public class TextEditorTests
{
    [Test]
    public async Task RandomEditsUndoAndRedoExactly()
    {
        // Seeded random typing, deletion, selection replacement and undo/redo: every state is recorded,
        // undo must walk back through them exactly, and redo forward again.
        var rng = new Random(1234);
        for (int round = 0; round < 20; round++)
        {
            var ed = new TextEditor(16) { Multiline = true };
            ed.SetText(new string('q', rng.Next(0, 1200)));
            var states = new List<string> { ed.Text.ToString() };
            for (int step = 0; step < 300; step++)
            {
                int op = rng.Next(10);
                if (op < 2 && ed.CanUndo) { ed.Undo(); states.RemoveAt(states.Count - 1); continue; }
                int a = rng.Next(ed.Length + 1), b = rng.Next(ed.Length + 1);
                if (op < 5) ed.MoveTo(a); else ed.Select(a, b);
                int version = ed.TextVersion;
                if (op < 8) ed.Insert(rng.Next(4) == 0 ? new string('w', rng.Next(1, 300)) : rng.Next(5) == 0 ? " " : "z");
                else if (op == 8) ed.DeleteBackward(word: rng.Next(2) == 0);
                else ed.DeleteForward(word: rng.Next(2) == 0);
                if (ed.TextVersion == version) continue;
                // Coalesced edits share an undo step: keep only the state before each step.
                string now = ed.Text.ToString();
                ed.Undo();
                string undone = ed.Text.ToString();
                ed.Redo();
                await Assert.That(ed.Text.ToString()).IsEqualTo(now);
                if (undone == states[^1]) states.Add(now);
                else states[^1] = now; // merged into the previous step
            }
            for (int i = states.Count - 1; i > 0; i--)
            {
                await Assert.That(ed.Text.ToString()).IsEqualTo(states[i]);
                ed.Undo();
            }
            await Assert.That(ed.Text.ToString()).IsEqualTo(states[0]);
        }
    }

    [Test]
    public async Task ReplacingALargeSelectionGrowsTheUndoLogSafely()
    {
        // Regression: removing more characters than the undo arena had free compacted the log while the
        // new entry was half written, and threw "Source array was not long enough".
        string original = new string('a', 600) + " " + new string('b', 399);
        var ed = new TextEditor(2048) { Multiline = true };
        ed.SetText(original);
        ed.MoveTo(0);
        ed.Insert("one two ");                   // some history in the arena first
        ed.Undo();                               // ...and a discarded redo branch, so slots get recycled
        ed.Insert("x");
        string before = ed.Text.ToString();
        ed.SelectAll();
        ed.Insert("y");                          // removes ~1,000 characters in one edit
        await Assert.That(ed.Text.ToString()).IsEqualTo("y");
        ed.SelectAll();
        ed.DeleteBackward();
        await Assert.That(ed.Length).IsEqualTo(0);
        ed.Undo();
        await Assert.That(ed.Text.ToString()).IsEqualTo("y");
        ed.Undo();
        await Assert.That(ed.Text.ToString()).IsEqualTo(before);
        ed.Undo();
        await Assert.That(ed.Text.ToString()).IsEqualTo(original);
        ed.Redo();
        ed.Redo();
        await Assert.That(ed.Text.ToString()).IsEqualTo("y");
    }
    [Test]
    public async Task TypingMovesTheCaretAndReplacesTheSelection()
    {
        var ed = new TextEditor();
        ed.Insert("hello world");
        await Assert.That(ed.Text.ToString()).IsEqualTo("hello world");
        await Assert.That(ed.Caret).IsEqualTo(11);
        ed.Move(CaretMove.WordLeft, extend: true);
        await Assert.That(ed.SelectedText.ToString()).IsEqualTo("world");
        ed.Insert("there");
        await Assert.That(ed.Text.ToString()).IsEqualTo("hello there");
        await Assert.That(ed.HasSelection).IsFalse();
        ed.Move(CaretMove.Start);
        ed.Move(CaretMove.WordRight);
        await Assert.That(ed.Caret).IsEqualTo(5);
        ed.Move(CaretMove.WordRight, extend: true);  // skips the space, then the word
        await Assert.That(ed.SelectedText.ToString()).IsEqualTo(" there");
        ed.Move(CaretMove.Left);                     // collapses to the selection's start, not past it
        await Assert.That(ed.Caret).IsEqualTo(5);
    }

    [Test]
    public async Task DeletingByCharacterAndByWord()
    {
        var ed = new TextEditor("one two three");
        ed.DeleteBackward(word: true);
        await Assert.That(ed.Text.ToString()).IsEqualTo("one two ");
        ed.DeleteBackward();
        await Assert.That(ed.Text.ToString()).IsEqualTo("one two");
        ed.MoveTo(0);
        ed.DeleteForward(word: true);
        await Assert.That(ed.Text.ToString()).IsEqualTo(" two");
        ed.DeleteForward();
        await Assert.That(ed.Text.ToString()).IsEqualTo("two");
    }

    [Test]
    public async Task UndoGoesBackWordByWordAndRedoReplays()
    {
        var ed = new TextEditor();
        foreach (char c in "the quick fox") ed.Insert([c]);
        ed.Undo();
        await Assert.That(ed.Text.ToString()).IsEqualTo("the quick ");
        ed.Undo();
        await Assert.That(ed.Text.ToString()).IsEqualTo("the ");
        ed.Redo();
        await Assert.That(ed.Text.ToString()).IsEqualTo("the quick ");
        await Assert.That(ed.Caret).IsEqualTo(10);

        // A run of Backspaces is one step.
        ed.Redo();
        for (int i = 0; i < 5; i++) ed.DeleteBackward();
        await Assert.That(ed.Text.ToString()).IsEqualTo("the quic");
        ed.Undo();
        await Assert.That(ed.Text.ToString()).IsEqualTo("the quick fox");
        await Assert.That(ed.Caret).IsEqualTo(13);

        // A new edit discards the redo branch.
        ed.Undo();
        ed.Insert("!");
        await Assert.That(ed.CanRedo).IsFalse();
    }

    [Test]
    public async Task SingleLineTurnsLineBreaksIntoSpacesAndRespectsMaxLength()
    {
        var ed = new TextEditor { MaxLength = 8 };
        ed.Insert("a\nb\r\nc");
        await Assert.That(ed.Text.ToString()).IsEqualTo("a b  c");
        ed.Insert("123456");
        await Assert.That(ed.Text.ToString()).IsEqualTo("a b  c12");
        var multi = new TextEditor { Multiline = true };
        multi.Insert("a\nb");
        await Assert.That(multi.Text.ToString()).IsEqualTo("a\nb");
    }

    [Test]
    public async Task TheCaretNeverSplitsASurrogatePair()
    {
        var ed = new TextEditor("a😀b");
        ed.Move(CaretMove.Left);
        ed.Move(CaretMove.Left);
        await Assert.That(ed.Caret).IsEqualTo(1);
        ed.Move(CaretMove.Right);
        await Assert.That(ed.Caret).IsEqualTo(3);
        ed.DeleteBackward();
        await Assert.That(ed.Text.ToString()).IsEqualTo("ab");
    }

    [Test]
    public async Task CaretAndDeleteStepOverWholeGraphemeClusters()
    {
        // Family emoji (4 people joined by ZWJ: 11 UTF-16 units), a flag (2 regional indicators: 4 units),
        // e + combining acute (2 units), CRLF (2 units).
        const string family = "👨‍👩‍👧‍👦", flag = "🇯🇵", accented = "é";
        var ed = new TextEditor { Multiline = true };
        ed.SetText("a" + family + flag + accented + "\r\nb");
        ed.MoveTo(0);
        int[] expected = [1, 1 + family.Length, 1 + family.Length + 4, 1 + family.Length + 6, 1 + family.Length + 8, 1 + family.Length + 9];
        foreach (int stop in expected)
        {
            ed.Move(CaretMove.Right);
            await Assert.That(ed.Caret).IsEqualTo(stop);
        }
        for (int i = expected.Length - 2; i >= 0; i--)
        {
            ed.Move(CaretMove.Left);
            await Assert.That(ed.Caret).IsEqualTo(expected[i]);
        }

        // Delete removes the whole family; Backspace after the flag removes both indicators.
        ed.MoveTo(1);
        ed.DeleteForward();
        await Assert.That(ed.Text.ToString()).IsEqualTo("a" + flag + accented + "\r\nb");
        ed.MoveTo(5);
        ed.DeleteBackward();
        await Assert.That(ed.Text.ToString()).IsEqualTo("a" + accented + "\r\nb");

        // Backspace after a combining mark removes just the mark; after an emoji's VS16, the whole emoji.
        ed.MoveTo(3);
        ed.DeleteBackward();
        await Assert.That(ed.Text.ToString()).IsEqualTo("ae\r\nb");
        ed.SetText("x❤️");
        ed.DeleteBackward();
        await Assert.That(ed.Text.ToString()).IsEqualTo("x");
    }

    [Test]
    [NotInParallel] // allocation counters
    public async Task GraphemeStepsAllocateNothing()
    {
        var ed = new TextEditor("👨‍👩‍👧‍👦 café 🇯🇵 é " + new string('q', 2000));
        for (int i = 0; i < 2; i++) { ed.Move(CaretMove.Start); while (ed.Caret < ed.Length) ed.Move(CaretMove.Right); while (ed.Caret > 0) ed.Move(CaretMove.Left); }
        long before = GC.GetAllocatedBytesForCurrentThread();
        ed.Move(CaretMove.Start);
        while (ed.Caret < ed.Length) ed.Move(CaretMove.Right);
        while (ed.Caret > 0) ed.Move(CaretMove.Left);
        await Allocations.AssertNone(GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Test]
    public async Task SelectWordPicksTheRunUnderTheIndex()
    {
        var ed = new TextEditor("foo, bar_baz qux");
        ed.SelectWord(7);
        await Assert.That(ed.SelectedText.ToString()).IsEqualTo("bar_baz");
        ed.SelectWord(3);
        await Assert.That(ed.SelectedText.ToString()).IsEqualTo(",");
    }
}

/// <summary>text fields in the element tree: caret, selection, composition, keys, pointer, allocations.</summary>
public class TextFieldTests
{
    // FakeShaper at the default 14 px: every character is 7 px wide; line height 14. Field padding 8 × 6.
    private const float Advance = 7, PadX = 8, PadY = 6;

    private sealed class Clipboard : ITextInputHost
    {
        public string Text = "";
        public void StartTextInput() { }
        public void StopTextInput() { }
        public void SetTextInputArea(RectF area, float caretX) { }
        public void SetClipboardText(ReadOnlySpan<char> text) => Text = text.ToString();
        public int GetClipboardText(ref char[] buffer)
        {
            if (buffer.Length < Text.Length) buffer = new char[Text.Length];
            Text.CopyTo(buffer);
            return Text.Length;
        }
    }

    private sealed class Harness
    {
        public readonly RecordingSink Sink = new();
        public readonly ElementTree<Msg> Tree;
        public readonly Ui<Msg> Ui = new();
        public readonly TextEditor Editor;
        public readonly Clipboard Host = new();
        public string? Placeholder;
        public float Width = 200;
        public double Now;

        public Harness(TextEditor editor)
        {
            Editor = editor;
            Sink.Compositor.Apply(CompositorCommand.Viewport(400, 300, 1, 0));
            Tree = new ElementTree<Msg>(Sink) { Shaper = new FakeShaper() };
            Tree.Attach(Ui);
            Render();
        }

        public int Id => Tree.FindChild(ElementTree<Msg>.RootVisualId, 1);

        public void Render()
        {
            Ui.Reset(400, 300);
            Ui.Root.AlignItems(Align.Start);
            Ui.TextField(Editor, Placeholder).Key(1).Width(Width);
            Ui.Box().Key(2).Size(50, 20).OnClick(Msg.Toggle);
            Tree.Update(Ui, Now += 0.01);
        }

        // What UiApp does with each kind of input.
        public void Key(int key, KeyModifiers modifiers = KeyModifiers.None)
        {
            var ev = new PlatformEvent { Kind = PlatformEventKind.KeyDown, Key = key, Modifiers = modifiers };
            if (Tree.EditorKey(in ev, Host, Now += 0.01) == EditResult.TextChanged) Render();
        }

        public void Type(string text)
        {
            foreach (char c in text)
            {
                var ev = new PlatformEvent { Kind = PlatformEventKind.TextInput };
                ev.SetText([c]);
                if (Tree.EditorText(in ev, Now += 0.01) == EditResult.TextChanged) Render();
            }
        }

        public void Compose(string text, int cursor)
        {
            var ev = new PlatformEvent { Kind = PlatformEventKind.TextEditing, EditCursor = cursor };
            ev.SetText(text);
            if (Tree.EditorText(in ev, Now += 0.01) == EditResult.TextChanged) Render();
        }

        public void Click(int index, int clicks = 1, KeyModifiers modifiers = KeyModifiers.None)
        {
            RectF r = Tree.LayoutRect(Id);
            Tree.EditorPointerDown(Id, r.X + PadX + index * Advance + 1, r.Y + PadY + 3, clicks, modifiers, null, Now += 0.01);
            Tree.EditorPointerUp();
        }

        public Vector3 Caret
        {
            get
            {
                Sink.Compositor.TryGetCaret(out int id, out Vector3 caret);
                return id == Id ? caret : new Vector3(float.NaN);
            }
        }

        public string Shown => Tree.GetTextLayout(Id)!.Text.ToString();
    }

    [Test]
    public async Task ClickingFocusesAndPlacesTheCaret()
    {
        var h = new Harness(new TextEditor("hello world"));
        await Assert.That(h.Sink.Compositor.TryGetCaret(out _, out _)).IsFalse();
        h.Click(3);
        await Assert.That(h.Tree.FocusedEditor).IsSameReferenceAs(h.Editor);
        await Assert.That(h.Editor.Caret).IsEqualTo(3);
        await Assert.That(h.Caret).IsEqualTo(new Vector3(PadX + 3 * Advance, PadY, 14));

        h.Click(8, modifiers: KeyModifiers.Shift);
        await Assert.That(h.Editor.SelectedText.ToString()).IsEqualTo("lo wo");
        await Assert.That(h.Sink.Compositor.DecorationCount(h.Id)).IsEqualTo(1);

        h.Click(7, clicks: 2);
        await Assert.That(h.Editor.SelectedText.ToString()).IsEqualTo("world");
        h.Click(1, clicks: 3);
        await Assert.That(h.Editor.SelectedText.ToString()).IsEqualTo("hello world");

        // Clicking elsewhere takes the focus away: no caret, no selection drawn.
        h.Tree.PointerDown(h.Tree.FindChild(ElementTree<Msg>.RootVisualId, 2), h.Now);
        await Assert.That(h.Tree.FocusedEditor).IsNull();
        await Assert.That(h.Sink.Compositor.TryGetCaret(out _, out _)).IsFalse();
        await Assert.That(h.Sink.Compositor.DecorationCount(h.Id)).IsEqualTo(0);
    }

    [Test]
    public async Task DraggingExtendsTheSelection()
    {
        var h = new Harness(new TextEditor("abcdefghij"));
        RectF r = h.Tree.LayoutRect(h.Id);
        float y = r.Y + PadY + 3;
        h.Tree.EditorPointerDown(h.Id, r.X + PadX + 2 * Advance, y, 1, KeyModifiers.None, null, 0);
        await Assert.That(h.Tree.EditorPointerMove(r.X + PadX + 6 * Advance, y + 40, null, 0)).IsTrue(); // vertical drift is fine
        await Assert.That(h.Editor.SelectedText.ToString()).IsEqualTo("cdef");
        await Assert.That(h.Tree.EditorPointerUp()).IsTrue();
        await Assert.That(h.Tree.EditorPointerMove(r.X, y, null, 0)).IsFalse();
    }

    [Test]
    public async Task TypingReShapesOnlyTheFieldAndMovesTheCaret()
    {
        var h = new Harness(new TextEditor("ab"));
        h.Click(2);
        int textRuns = h.Sink.TextRuns;
        h.Type("cd");
        await Assert.That(h.Editor.Text.ToString()).IsEqualTo("abcd");
        await Assert.That(h.Shown).IsEqualTo("abcd");
        await Assert.That(h.Caret.X).IsEqualTo(PadX + 4 * Advance);
        await Assert.That(h.Sink.TextRuns - textRuns).IsEqualTo(2); // one glyph run per keystroke, this field's

        h.Key(Keys.Left, KeyModifiers.Shift);
        h.Key(Keys.Left, KeyModifiers.Shift);
        await Assert.That(h.Editor.SelectedText.ToString()).IsEqualTo("cd");
        h.Key(Keys.Backspace);
        await Assert.That(h.Shown).IsEqualTo("ab");
        h.Key('z', KeyModifiers.Ctrl);
        await Assert.That(h.Shown).IsEqualTo("abcd");
        h.Key('z', KeyModifiers.Ctrl | KeyModifiers.Shift);
        await Assert.That(h.Shown).IsEqualTo("ab");
        h.Key(Keys.Home);
        await Assert.That(h.Caret.X).IsEqualTo(PadX);
        h.Key(Keys.Escape);
        await Assert.That(h.Tree.FocusedEditor).IsNull();
    }

    [Test]
    public async Task PrintableKeysAreSwallowedButAppShortcutsPassThrough()
    {
        var h = new Harness(new TextEditor("x"));
        h.Click(1);
        var a = new PlatformEvent { Kind = PlatformEventKind.KeyDown, Key = 'a' };
        await Assert.That(h.Tree.EditorKey(in a, h.Host, 0)).IsEqualTo(EditResult.Handled);
        var save = new PlatformEvent { Kind = PlatformEventKind.KeyDown, Key = 's', Modifiers = KeyModifiers.Ctrl };
        await Assert.That(h.Tree.EditorKey(in save, h.Host, 0)).IsEqualTo(EditResult.None);
        var tab = new PlatformEvent { Kind = PlatformEventKind.KeyDown, Key = Keys.Tab };
        await Assert.That(h.Tree.EditorKey(in tab, h.Host, 0)).IsEqualTo(EditResult.None);
        var enter = new PlatformEvent { Kind = PlatformEventKind.KeyDown, Key = Keys.Enter };
        await Assert.That(h.Tree.EditorKey(in enter, h.Host, 0)).IsEqualTo(EditResult.None); // single-line: submit is the app's
    }

    [Test]
    public async Task CutCopyPasteGoThroughTheHostClipboard()
    {
        var h = new Harness(new TextEditor("copy me"));
        h.Click(0);
        h.Key(Keys.Right, KeyModifiers.Ctrl | KeyModifiers.Shift);
        h.Key('c', KeyModifiers.Ctrl);
        await Assert.That(h.Host.Text).IsEqualTo("copy");
        h.Key(Keys.End);
        h.Key('v', KeyModifiers.Ctrl);
        await Assert.That(h.Shown).IsEqualTo("copy mecopy");
        h.Key('a', KeyModifiers.Ctrl);
        h.Key('x', KeyModifiers.Ctrl);
        await Assert.That(h.Host.Text).IsEqualTo("copy mecopy");
        await Assert.That(h.Shown).IsEqualTo("");
    }

    [Test]
    public async Task ALongLineScrollsToKeepTheCaretInView()
    {
        var h = new Harness(new TextEditor(new string('m', 100))); // 700 px of text in a 184 px box
        h.Click(0);
        h.Key(Keys.End);
        float contentRight = h.Width - PadX;
        await Assert.That(h.Caret.X).IsLessThanOrEqualTo(contentRight).And.IsGreaterThan(contentRight - 2);
        h.Key(Keys.Home);
        await Assert.That(h.Caret.X).IsEqualTo(PadX);
        h.Key(Keys.End);
        h.Key(Keys.Left);
        await Assert.That(h.Caret.X).IsEqualTo(contentRight - 1 - Advance); // inside the box: no scroll needed
    }

    [Test]
    public async Task CompositionShowsInlineUnderlinedThenCommits()
    {
        var h = new Harness(new TextEditor("ab"));
        h.Click(1);
        h.Compose("にほ", 2);
        await Assert.That(h.Shown).IsEqualTo("aにほb");
        await Assert.That(h.Editor.Text.ToString()).IsEqualTo("ab"); // not committed
        await Assert.That(h.Caret.X).IsEqualTo(PadX + 3 * Advance); // after the composition's cursor
        await Assert.That(h.Sink.Compositor.DecorationCount(h.Id)).IsEqualTo(1); // its underline
        h.Compose("にほん", 1);
        await Assert.That(h.Caret.X).IsEqualTo(PadX + 2 * Advance);

        // The IME commits: the composition ends and the text is typed.
        h.Compose("", 0);
        h.Type("日本");
        await Assert.That(h.Shown).IsEqualTo("a日本b");
        await Assert.That(h.Editor.Caret).IsEqualTo(3);
        await Assert.That(h.Sink.Compositor.DecorationCount(h.Id)).IsEqualTo(0);
        await Assert.That(h.Tree.TryGetTextInputArea(null, out RectF area, out float caretX)).IsTrue();
        await Assert.That(caretX).IsEqualTo(PadX + 3 * Advance);
        await Assert.That(area.Height).IsEqualTo(14f);
    }

    [Test]
    public async Task MultilineFieldsMoveByLineAndKeepTheColumn()
    {
        var ed = new TextEditor { Multiline = true };
        ed.SetText("first line\nab\nthird line");
        var h = new Harness(ed);
        h.Click(0);
        h.Key(Keys.Right); h.Key(Keys.Right); h.Key(Keys.Right); h.Key(Keys.Right); h.Key(Keys.Right); h.Key(Keys.Right); // col 6
        h.Key(Keys.Down);
        await Assert.That(ed.Caret).IsEqualTo(13); // "ab" is short: its end
        h.Key(Keys.Down);
        await Assert.That(ed.Caret).IsEqualTo(14 + 6); // back to column 6 (sticky)
        await Assert.That(h.Caret.Y).IsEqualTo(PadY + 2 * 14);
        h.Key(Keys.Home);
        await Assert.That(ed.Caret).IsEqualTo(14);
        h.Key(Keys.Enter);
        await Assert.That(h.Shown).IsEqualTo("first line\nab\n\nthird line");
        await Assert.That(h.Caret.Y).IsEqualTo(PadY + 3 * 14);

        // A selection over line breaks highlights each line it covers ("ab" and the empty line).
        h.Key(Keys.Up, KeyModifiers.Shift);
        h.Key(Keys.Up, KeyModifiers.Shift);
        await Assert.That(h.Editor.SelectedText.ToString()).IsEqualTo("ab\n\n");
        await Assert.That(h.Sink.Compositor.DecorationCount(h.Id)).IsEqualTo(2);
    }

    [Test]
    public async Task AnEmptyFieldShowsADimmedPlaceholder()
    {
        var ed = new TextEditor();
        var h = new Harness(ed) { Placeholder = "Search" };
        h.Render();
        await Assert.That(h.Shown).IsEqualTo("Search");
        await Assert.That(h.Sink.LastTextColor.Value.W).IsEqualTo(Theme.Dark.Text.A * ElementTree<Msg>.PlaceholderAlpha).Within(0.001f);
        h.Click(4);
        await Assert.That(ed.Caret).IsEqualTo(0);
        await Assert.That(h.Caret.X).IsEqualTo(PadX);
        h.Type("x");
        await Assert.That(h.Shown).IsEqualTo("x");
        await Assert.That(h.Sink.LastTextColor.Value.W).IsEqualTo(Theme.Dark.Text.A).Within(0.001f);
    }

    [Test]
    [NotInParallel] // allocation counters
    public async Task TypingIntoAThousandCharacterFieldAllocatesNothing()
    {
        var ed = new TextEditor { Multiline = true };
        ed.SetText(Lorem(1000));
        var h = new Harness(ed) { Width = 380 };
        h.Render();
        h.Click(5);
        h.Key(Keys.End, KeyModifiers.Ctrl);
        // Warm up: buffers grow to their high-water marks (text, undo log, shaping, layout, glyph runs).
        const string Words = "the quick brown fox jumps over the lazy dog ";
        for (int i = 0; i < 6; i++) TypeAll(h, Words);
        for (int i = 0; i < 40; i++) h.Key(Keys.Backspace);
        ed.SetText(Lorem(1000)); // forgets the undo history but keeps every buffer
        h.Render();
        h.Key(Keys.End, KeyModifiers.Ctrl);

        long allocated;
        using (NoGc.Region())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 4; i++) TypeAll(h, Words);
            h.Key(Keys.Backspace);
            h.Key(Keys.Left, KeyModifiers.Ctrl | KeyModifiers.Shift);
            h.Key('z', KeyModifiers.Ctrl);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }
        await Assert.That(ed.Length).IsGreaterThan(1000);
        await Allocations.AssertNone(allocated);
    }

    private static readonly PlatformEvent[] s_chars = new PlatformEvent[128];

    // Pre-built TextInput events: building one per keystroke in the loop is the test's own work.
    private static void TypeAll(Harness h, string text)
    {
        foreach (char c in text)
        {
            ref PlatformEvent ev = ref s_chars[c];
            if (ev.Kind != PlatformEventKind.TextInput)
            {
                ev.Kind = PlatformEventKind.TextInput;
                ev.SetText([c]);
            }
            if (h.Tree.EditorText(in ev, h.Now += 0.033) == EditResult.TextChanged) h.Render();
        }
    }

    private static string Lorem(int length)
    {
        const string Source = "Lorem ipsum dolor sit amet, consectetur adipiscing elit, sed do eiusmod tempor incididunt ut labore et dolore magna aliqua. ";
        var chars = new char[length];
        for (int i = 0; i < length; i++) chars[i] = Source[i % Source.Length];
        return new string(chars);
    }
}
