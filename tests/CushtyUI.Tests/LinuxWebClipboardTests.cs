using CushtyUI.Platform.Linux;

namespace CushtyUI.Tests;

// What a page copied is read as on Linux: the text type its toolkit offers that the window's clipboard takes.
public class LinuxWebClipboardTests
{
    [Test]
    public async Task UnicodeTextIsReadFirst()
    {
        string[] gtk = ["text/html", "TEXT", "text/plain", "text/plain;charset=utf-8", "UTF8_STRING"];
        await Assert.That(WebCompositor.TextTypeOf(gtk)).IsEqualTo("text/plain;charset=utf-8");
    }

    [Test]
    public async Task TypesMatchWhateverTheirCase()
    {
        await Assert.That(WebCompositor.TextTypeOf(["image/png", "Text/Plain;Charset=UTF-8"]))
            .IsEqualTo("Text/Plain;Charset=UTF-8");
        await Assert.That(WebCompositor.TextTypeOf(["STRING", "TEXT"])).IsEqualTo("TEXT");
    }

    [Test]
    public async Task NoTextIsNotRead()
    {
        await Assert.That(WebCompositor.TextTypeOf(["image/png", "text/uri-list"])).IsNull();
        await Assert.That(WebCompositor.TextTypeOf([])).IsNull();
    }
}
