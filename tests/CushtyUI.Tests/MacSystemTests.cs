using System.Runtime.Versioning;
using CushtyUI.Platform;
using CushtyUI.Platform.Cocoa;

namespace CushtyUI.Tests;

// What a Mac app takes from the system: its accent colour, and shortcuts as its menus show them.
[SupportedOSPlatform("macos")]
public sealed class MacSystemTests
{
    private static void MacOnly()
    {
        if (!OperatingSystem.IsMacOS())
        {
            Skip.Test("the Mac's own");
        }
    }

    [Test]
    public async Task TheSystemAccentIsAColour()
    {
        MacOnly();
        ColorF? accent = CocoaApp.AccentColor;
        Console.WriteLine($"accent: {accent}");
        await Assert.That(accent).IsNotNull();
        await Assert.That(accent!.Value.A).IsEqualTo(1f);
        await Assert.That(accent.Value.R + accent.Value.G + accent.Value.B).IsGreaterThan(0f);
    }

    // A menu item's key equivalent: the character AppKit shows for the key, ⌘ for Ctrl, ⌃ for Meta.
    [Test]
    public async Task AShortcutIsAMenuItemsKeyEquivalent()
    {
        MacOnly();
        const nint Command = 1 << 20, Option = 1 << 19, Shift = 1 << 17, Control = 1 << 18;
        var saveAs = new KeyChord(Keys.S, KeyModifiers.Ctrl | KeyModifiers.Shift);
        await Assert.That(CocoaMenus.KeyEquivalent(saveAs)).IsEqualTo(("s", Command | Shift));
        await Assert.That(CocoaMenus.KeyEquivalent(new KeyChord(Keys.Enter, KeyModifiers.Alt)))
            .IsEqualTo(("\r", Option));
        await Assert.That(CocoaMenus.KeyEquivalent(new KeyChord(Keys.F5, KeyModifiers.Meta)))
            .IsEqualTo(("\uF708", Control));
        await Assert.That(CocoaMenus.KeyEquivalent(new KeyChord('=', KeyModifiers.Ctrl))).IsEqualTo(("=", Command));
        await Assert.That(CocoaMenus.KeyEquivalent(default).Key).IsEqualTo("");
    }

    // A title bar of the app's own keeps the system's close, minimise and zoom buttons: the style draws none and has
    // a system title bar's height, and the window shows AppKit's.
    [Test]
    public async Task AnAppsTitleBarKeepsTheTrafficLights()
    {
        MacOnly();
        FrameStyle style = FrameStyle.Current;
        await Assert.That(style.Name).IsEqualTo("macos");
        await Assert.That(style.ButtonsStart.Length + style.ButtonsEnd.Length).IsEqualTo(0);
        await Assert.That(style.TitleBarHeight).IsEqualTo(28f);
    }
}
