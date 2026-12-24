using CushtyUI.Platform;
using CushtyUI.Platform.Cocoa;

namespace CushtyUI.Tests;

// A Mac's shortcuts: ⌘ is the key they are held with, reported as Ctrl so a page's Ctrl shortcuts are a Mac's ⌘ ones,
// and shown with the Mac's own signs in its own order.
public sealed class MacShortcutTests
{
    private const ulong ShiftFlag = 1 << 17, ControlFlag = 1 << 18, OptionFlag = 1 << 19, CommandFlag = 1 << 20;

    private static string Mac(int key, KeyModifiers modifiers)
    {
        Span<char> text = stackalloc char[32];
        return new string(text[..new KeyChord(key, modifiers).FormatMac(text)]);
    }

    [Test]
    public async Task ShortcutsShowTheMacsSignsInItsOrder()
    {
        await Assert.That(Mac('s', KeyModifiers.Ctrl)).IsEqualTo("⌘S");
        await Assert.That(Mac('s', KeyModifiers.Ctrl | KeyModifiers.Shift)).IsEqualTo("⇧⌘S");
        KeyModifiers all = KeyModifiers.Ctrl | KeyModifiers.Alt | KeyModifiers.Shift | KeyModifiers.Meta;
        await Assert.That(Mac('k', all)).IsEqualTo("⌃⌥⇧⌘K");
        await Assert.That(Mac(',', KeyModifiers.Ctrl)).IsEqualTo("⌘,");
        await Assert.That(Mac(Keys.F5, KeyModifiers.None)).IsEqualTo("F5");
    }

    [Test]
    public async Task KeysWithASignShowIt()
    {
        await Assert.That(Mac(Keys.Enter, KeyModifiers.Ctrl)).IsEqualTo("⌘↩");
        await Assert.That(Mac(Keys.Backspace, KeyModifiers.Alt)).IsEqualTo("⌥⌫");
        await Assert.That(Mac(Keys.Escape, KeyModifiers.None)).IsEqualTo("⎋");
        await Assert.That(Mac(Keys.Left, KeyModifiers.Ctrl | KeyModifiers.Shift)).IsEqualTo("⇧⌘←");
        await Assert.That(Mac(Keys.Space, KeyModifiers.Meta)).IsEqualTo("⌃Space");
    }

    [Test]
    public async Task CommandIsCtrlAndControlIsMeta()
    {
        await Assert.That(CocoaKeys.Modifiers(CommandFlag)).IsEqualTo(KeyModifiers.Ctrl);
        await Assert.That(CocoaKeys.Modifiers(ControlFlag)).IsEqualTo(KeyModifiers.Meta);
        await Assert.That(CocoaKeys.Modifiers(OptionFlag | ShiftFlag)).IsEqualTo(KeyModifiers.Alt | KeyModifiers.Shift);
        // The ⌘ key itself, held alone, is a Ctrl key.
        await Assert.That(Keys.IsModifier(CocoaKeys.Named(0x37))).IsTrue();
        await Assert.That(CocoaKeys.Named(0x37)).IsEqualTo(CocoaKeys.Named(0x3B) - 3);
    }
}
