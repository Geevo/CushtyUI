using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI.Tests;

/// <summary>The editing model behind a text field (no layout involved).</summary>
public class TextEditorTests
{
    [Test]
    [NotInParallel]
    public async Task FilteredPasteReusesStorageAndRespectsTheSelection()
    {
        var editor = new TextEditor("before") { Filter = TextFilter.Number };
        string paste = string.Concat(Enumerable.Repeat("1a2b", 4096));
        editor.SelectAll();
        editor.Insert(paste);
        editor.Undo();
        long allocated;
        using (NoGc.Region())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            editor.Insert(paste);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        await Assert.That(allocated).IsLessThan(4096L);
        await Assert.That(editor.Value).IsEqualTo(string.Concat(Enumerable.Repeat("12", 4096)));
        editor.Undo();
        await Assert.That(editor.Value).IsEqualTo("before");
        editor.MaxLength = 5;
        editor.Select(1, 4);
        editor.Insert(new string('x', 1000));
        await Assert.That(editor.HasSelection).IsTrue();
        editor.Insert(paste);
        await Assert.That(editor.Value).IsEqualTo("b12re");
    }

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
                if (op < 2 && ed.CanUndo)
                {
                    ed.Undo();
                    states.RemoveAt(states.Count - 1);
                    continue;
                }

                int anchor = rng.Next(ed.Length + 1), caret = rng.Next(ed.Length + 1);
                if (op < 5)
                {
                    ed.MoveTo(anchor);
                }
                else
                {
                    ed.Select(anchor, caret);
                }

                int version = ed.TextVersion;
                if (op < 8)
                {
                    ed.Insert(rng.Next(4) == 0 ? new string('w', rng.Next(1, 300)) : rng.Next(5) == 0 ? " " : "z");
                }
                else if (op == 8)
                {
                    ed.DeleteBackward(word: rng.Next(2) == 0);
                }
                else
                {
                    ed.DeleteForward(word: rng.Next(2) == 0);
                }

                if (ed.TextVersion == version)
                {
                    continue;
                }
                // Coalesced edits share an undo step: keep only the state before each step.
                string now = ed.Text.ToString();
                ed.Undo();
                string undone = ed.Text.ToString();
                ed.Redo();
                await Assert.That(ed.Text.ToString()).IsEqualTo(now);
                if (undone == states[^1])
                {
                    states.Add(now);
                }
                else
                {
                    states[^1] = now; // merged into the previous step
                }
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
        // To the word's end on macOS, the next word's start elsewhere.
        bool mac = WordBoundaries.PlatformStyle == WordStyle.MacOS;
        ed.Move(CaretMove.Start);
        ed.Move(CaretMove.WordRight);
        await Assert.That(ed.Caret).IsEqualTo(mac ? 5 : 6);
        ed.Move(CaretMove.WordRight, extend: true);
        await Assert.That(ed.SelectedText.ToString()).IsEqualTo(mac ? " there" : "there");
        ed.Move(CaretMove.Left);                     // collapses to the selection's start, not past it
        await Assert.That(ed.Caret).IsEqualTo(mac ? 5 : 6);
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
        ed.DeleteForward(word: true);                // the spaces after the word go too, but on macOS
        bool mac = WordBoundaries.PlatformStyle == WordStyle.MacOS;
        await Assert.That(ed.Text.ToString()).IsEqualTo(mac ? " two" : "two");
        ed.DeleteForward();
        await Assert.That(ed.Text.ToString()).IsEqualTo(mac ? "two" : "wo");
    }

    [Test]
    public async Task UndoGoesBackWordByWordAndRedoReplays()
    {
        var ed = new TextEditor();
        foreach (char letter in "the quick fox")
        {
            ed.Insert([letter]);
        }

        ed.Undo();
        await Assert.That(ed.Text.ToString()).IsEqualTo("the quick ");
        ed.Undo();
        await Assert.That(ed.Text.ToString()).IsEqualTo("the ");
        ed.Redo();
        await Assert.That(ed.Text.ToString()).IsEqualTo("the quick ");
        await Assert.That(ed.Caret).IsEqualTo(10);

        // A run of Backspaces is one step.
        ed.Redo();
        for (int i = 0; i < 5; i++)
        {
            ed.DeleteBackward();
        }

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

    // A redo put back what was typed, not what was kept: a single-line field's CRs came back.
    [Test]
    public async Task ARedoInASingleLineFieldKeepsItsLineBreaksSpaces()
    {
        var ed = new TextEditor();
        ed.Insert("a\rb\r\nc");
        await Assert.That(ed.Text.ToString()).IsEqualTo("a b  c");
        ed.Undo();
        ed.Redo();
        await Assert.That(ed.Text.ToString()).IsEqualTo("a b  c");
    }

    // A limit that fell inside a surrogate pair kept its first half, text no encoding can hold.
    [Test]
    [Arguments("😀", "abc")]
    [Arguments("d😀", "abcd")]
    [Arguments("😀😀", "abc")]
    public async Task MaxLengthNeverKeepsHalfASurrogatePair(string typed, string kept)
    {
        var ed = new TextEditor("abc") { MaxLength = 4 };
        ed.Move(CaretMove.End);
        ed.Insert(typed);
        string text = ed.Text.ToString();
        await Assert.That(text).IsEqualTo(kept);
        await Assert.That(char.IsSurrogate(text[^1])).IsFalse();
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
        const string Family = "👨‍👩‍👧‍👦", Flag = "🇯🇵", Accented = "é";
        var ed = new TextEditor { Multiline = true };
        ed.SetText("a" + Family + Flag + Accented + "\r\nb");
        ed.MoveTo(0);
        int[] expected =
        [
            1, 1 + Family.Length, 1 + Family.Length + 4, 1 + Family.Length + 6, 1 + Family.Length + 8,
            1 + Family.Length + 9,
        ];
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
        await Assert.That(ed.Text.ToString()).IsEqualTo("a" + Flag + Accented + "\r\nb");
        ed.MoveTo(5);
        ed.DeleteBackward();
        await Assert.That(ed.Text.ToString()).IsEqualTo("a" + Accented + "\r\nb");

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
        for (int i = 0; i < 2; i++)
        {
            ed.Move(CaretMove.Start);
            while (ed.Caret < ed.Length)
            {
                ed.Move(CaretMove.Right);
            }

            while (ed.Caret > 0)
            {
                ed.Move(CaretMove.Left);
            }
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        ed.Move(CaretMove.Start);
        while (ed.Caret < ed.Length)
        {
            ed.Move(CaretMove.Right);
        }

        while (ed.Caret > 0)
        {
            ed.Move(CaretMove.Left);
        }

        await Allocations.AssertNone(GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Test]
    public async Task SelectWordPicksTheRunUnderTheIndex()
    {
        var ed = new TextEditor("foo, bar_baz qux");
        ed.SelectWord(7);
        string word = WordBoundaries.PlatformStyle == WordStyle.Windows ? "bar_baz " : "bar_baz"; // + the space
        await Assert.That(ed.SelectedText.ToString()).IsEqualTo(word);
        ed.SelectWord(3);
        await Assert.That(ed.SelectedText.ToString()).IsEqualTo(",");
    }

    // A form has many fields nobody types in: the room for undoing is made by the first edit (3.4 KB a field).
    [Test, NotInParallel]
    public async Task AFieldNeverTypedInHasNoRoomForUndoing()
    {
        _ = new TextEditor();
        long before = GC.GetAllocatedBytesForCurrentThread();
        var editor = new TextEditor();
        long made = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(made).IsLessThan(700);

        editor.Insert("typed");
        await Assert.That(editor.Undo()).IsTrue();
        await Assert.That(editor.Text.ToString()).IsEqualTo("");
        await Assert.That(editor.Redo()).IsTrue();
        await Assert.That(editor.Text.ToString()).IsEqualTo("typed");
    }

    // Text being composed goes where the selection was from its first letter, and one undo brings back what was there.
    [Test]
    public async Task ComposingTakesTheSelectionsPlaceAndUndoesWithWhatWasCommitted()
    {
        var editor = new TextEditor("one two three");
        editor.Select(4, 7);
        editor.SetPreedit("に", 1);
        await Assert.That(editor.Text.ToString()).IsEqualTo("one  three");
        await Assert.That((editor.Caret, editor.HasSelection)).IsEqualTo((4, false));
        editor.SetPreedit("にほ", 2);
        editor.SetPreedit(default, 0);
        editor.Insert("日本");
        await Assert.That(editor.Text.ToString()).IsEqualTo("one 日本 three");
        editor.Undo();
        await Assert.That(editor.Text.ToString()).IsEqualTo("one two three");
        await Assert.That((editor.SelectionStart, editor.SelectionEnd)).IsEqualTo((4, 7));
        editor.Redo();
        await Assert.That(editor.Text.ToString()).IsEqualTo("one 日本 three");
    }

    // A composition given up leaves the selection's text out, as typing a letter and deleting it does; undo has it.
    [Test]
    public async Task AComposedWordGivenUpCanBeUndone()
    {
        var editor = new TextEditor("one two");
        editor.SelectAll();
        editor.SetPreedit("に", 1);
        editor.SetPreedit(default, 0);
        await Assert.That(editor.Text.ToString()).IsEqualTo("");
        editor.Undo();
        await Assert.That(editor.Text.ToString()).IsEqualTo("one two");
    }

    // A field that takes only some characters may take none of what is composed, so its selection waits for the commit;
    // a read-only one keeps its text whatever is composed.
    [Test]
    public async Task AFieldThatMayRefuseWhatIsComposedKeepsItsSelection()
    {
        var number = new TextEditor("123") { Filter = TextFilter.Number };
        number.SelectAll();
        number.SetPreedit("に", 1);
        number.SetPreedit(default, 0);
        number.Insert("に");
        await Assert.That(number.Text.ToString()).IsEqualTo("123");

        var fixedText = new TextEditor("123") { ReadOnly = true };
        fixedText.SelectAll();
        fixedText.SetPreedit("に", 1);
        await Assert.That(fixedText.Text.ToString()).IsEqualTo("123");
    }
}
