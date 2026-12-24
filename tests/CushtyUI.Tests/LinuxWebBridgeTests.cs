using CushtyUI.Platform.Linux;

namespace CushtyUI.Tests;

// What the app sends a page on Linux goes in a script, as a string literal: nothing in the text may end the string or
// the script, or the page would run what the app meant as text.
public class LinuxWebBridgeTests
{
    [Test]
    public async Task PlainTextIsQuotedAsItIs()
    {
        await Assert.That(LinuxWebView.ScriptString("The app heard you once."))
            .IsEqualTo("\"The app heard you once.\"");
    }

    [Test]
    public async Task QuotesAndBackslashesCantEndTheString()
    {
        await Assert.That(LinuxWebView.ScriptString("\"); alert(1); (\"\\"))
            .IsEqualTo("\"\\\"); alert(1); (\\\"\\\\\"");
    }

    [Test]
    public async Task LineBreaksOfEveryKindAreEscaped()
    {
        await Assert.That(LinuxWebView.ScriptString("a\nb\rc\u2028d\u2029e\0"))
            .IsEqualTo("\"a\\u000ab\\u000dc\\u2028d\\u2029e\\u0000\"");
    }

    [Test]
    public async Task ASurrogatePairIsEscapedHalfByHalf()
    {
        await Assert.That(LinuxWebView.ScriptString("\ud83d\ude00")).IsEqualTo("\"\\ud83d\\ude00\"");
    }
}
