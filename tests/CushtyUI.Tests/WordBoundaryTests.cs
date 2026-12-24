using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

/// <summary>
/// Ctrl+arrows, Ctrl+Backspace and a double-click by Unicode's word boundaries (UAX #29, through libunibreak), with
/// ICU's dictionaries for the scripts written without spaces, and each platform's way of moving right and taking a
/// word. Each case was once wrong: a Devanagari vowel sign counted as punctuation, a
/// Japanese sentence was one word and <c>don't</c> three.
/// </summary>
public class WordBoundaryTests
{
    // The breaker is installed with the first shaper a font library makes.
    private static void InstallBreaker()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        fonts.CreateShaper().Dispose();
    }

    [Test]
    public async Task ADevanagariVowelSignStaysInItsWord()
    {
        InstallBreaker();
        string text = "नमस्ते दुनिया";
        await Assert.That(TextEditor.WordAt(text, 1, WordStyle.Linux)).IsEqualTo((0, 6));
        await Assert.That(TextEditor.WordRight(text, 0, WordStyle.Linux)).IsEqualTo(7);
        await Assert.That(TextEditor.WordStart(text, text.Length)).IsEqualTo(7);
    }

    [Test]
    public async Task JapaneseIsCutIntoWordsByIcusDictionary()
    {
        InstallBreaker();
        string text = "東京タワーに行く";
        List<int> stops = [];
        for (int at = 0; at < text.Length;)
        {
            at = TextEditor.WordRight(text, at, WordStyle.MacOS);
            stops.Add(at);
        }

        await Assert.That(string.Join(" ", stops)).IsEqualTo("5 6 8");

        text = "私は東京に住んでいます";
        await Assert.That(TextEditor.WordAt(text, 3, WordStyle.Linux)).IsEqualTo((2, 4));
        await Assert.That(TextEditor.WordStart(text, 5)).IsEqualTo(4);
        await Assert.That(TextEditor.WordStart(text, 4)).IsEqualTo(2);
    }

    [Test]
    public async Task AnApostropheAndADecimalPointStayInTheirWord()
    {
        InstallBreaker();
        string text = "I don't owe 3.14 now";
        await Assert.That(TextEditor.WordAt(text, 3, WordStyle.Linux)).IsEqualTo((2, 7));
        await Assert.That(TextEditor.WordAt(text, 13, WordStyle.Linux)).IsEqualTo((12, 16));
        await Assert.That(TextEditor.WordEnd(text, 2)).IsEqualTo(7);
    }

    [Test]
    public async Task CtrlRightGoesToTheNextWordsStartOffMacOS()
    {
        string text = "one two,  three\nfour";
        await Assert.That(TextEditor.WordRight(text, 0, WordStyle.MacOS)).IsEqualTo(3);
        await Assert.That(TextEditor.WordRight(text, 0, WordStyle.Windows)).IsEqualTo(4);
        await Assert.That(TextEditor.WordRight(text, 0, WordStyle.Linux)).IsEqualTo(4);

        // Punctuation is a stop of its own, and a line's end stops at the next line's start.
        await Assert.That(TextEditor.WordRight(text, 4, WordStyle.Linux)).IsEqualTo(7);
        await Assert.That(TextEditor.WordRight(text, 7, WordStyle.Linux)).IsEqualTo(10);
        await Assert.That(TextEditor.WordRight(text, 10, WordStyle.Linux)).IsEqualTo(16);
        await Assert.That(TextEditor.WordStart(text, 16)).IsEqualTo(10);
    }

    [Test]
    public async Task AWindowsDoubleClickTakesTheSpacesAfterTheWord()
    {
        string text = "one two  three\nfour";
        await Assert.That(TextEditor.WordAt(text, 5, WordStyle.Windows)).IsEqualTo((4, 9));
        await Assert.That(TextEditor.WordAt(text, 5, WordStyle.Linux)).IsEqualTo((4, 7));
        await Assert.That(TextEditor.WordAt(text, 5, WordStyle.MacOS)).IsEqualTo((4, 7));

        // Not the line break after the last word of a line, nor spaces clicked on.
        await Assert.That(TextEditor.WordAt(text, 10, WordStyle.Windows)).IsEqualTo((9, 14));
        await Assert.That(TextEditor.WordAt(text, 7, WordStyle.Windows)).IsEqualTo((7, 9));
    }

    [Test]
    public async Task CtrlDeleteTakesTheWordAndTheSpacesAfterItOffMacOS()
    {
        var editor = new TextEditor("one two");
        editor.MoveTo(0);
        editor.DeleteForward(word: true);
        string expected = WordBoundaries.PlatformStyle == WordStyle.MacOS ? " two" : "two";
        await Assert.That(editor.Text.ToString()).IsEqualTo(expected);
    }
}
