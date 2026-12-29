using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

/// <summary>
/// A font installed while the app runs is found: text a missing script was drawn in boxes for is drawn in the new
/// font when the window is next activated, or comes to rest. Fallbacks are matched in a fontconfig file of the test's
/// own, whose font directory starts empty, so the system's fonts don't come into it.
/// </summary>
[NotInParallel("fonts")] // a font change has every text laid out again
public class FontsInstalledWhileRunningTests
{
    // fontconfig compares its directories' times with when it loaded, to the second: a font copied in within the
    // same second as the load (the first character looked for) isn't seen as new.
    private static readonly TimeSpan FontConfigResolution = TimeSpan.FromMilliseconds(1100);

    private static string FontDir => Path.Combine(AppContext.BaseDirectory, "Fonts");

    [Test]
    public async Task AFontInstalledIsFoundWhenTheWindowIsActivated()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("fontconfig is Linux only");
            return;
        }

        using var folder = new FontFolder();
        using FontLibrary fonts = folder.Library();
        RgbaImage expected = Reference();
        using var host = new HeadlessHost(new HebrewPage(), Options(fonts));
        host.Settle();
        await Assert.That(Same(host.Capture(), expected)).IsFalse(); // boxes: no font has Hebrew yet

        host.SetWindowActive(false);
        host.Settle();
        folder.Install();
        host.SetWindowActive(true);
        host.Settle();
        await Assert.That(Same(host.Capture(), expected)).IsTrue();
        await Assert.That(fonts.Generation).IsEqualTo(1);
    }

    [Test]
    public async Task AFontInstalledIsFoundAtRest()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("fontconfig is Linux only");
            return;
        }

        using var folder = new FontFolder();
        using FontLibrary fonts = folder.Library();
        RgbaImage expected = Reference();
        using var host = new HeadlessHost(new HebrewPage(), Options(fonts));
        host.Settle();
        folder.Install();
        host.Advance(UiContext.RestSeconds + 1);
        host.Settle();
        await Assert.That(Same(host.Capture(), expected)).IsTrue();
    }

    [Test]
    public async Task WithNothingMissingNothingIsLookedAtAgain()
    {
        using var folder = new FontFolder();
        using FontLibrary fonts = folder.Library();
        folder.Install();
        await Assert.That(fonts.RefreshFallbacks()).IsFalse(); // nothing was looked for and missed
        await Assert.That(fonts.Generation).IsEqualTo(0);
    }

    // The page as it draws with Noto Sans Hebrew registered from the start.
    private static RgbaImage Reference()
    {
        using FontLibrary fonts = UiFonts();
        fonts.AddFallback(Path.Combine(FontDir, "NotoSansHebrew.ttf"));
        using var host = new HeadlessHost(new HebrewPage(), Options(fonts));
        host.Settle();
        return host.Capture();
    }

    private static HeadlessOptions Options(FontLibrary fonts) => new() { Width = 300, Height = 80, Fonts = fonts };

    private static FontLibrary UiFonts()
    {
        var fonts = new FontLibrary();
        fonts.Add(Path.Combine(FontDir, "NotoSans-Regular.ttf"));
        fonts.Add(Path.Combine(FontDir, "NotoSans-SemiBold.ttf"));
        fonts.Add(Path.Combine(FontDir, "NotoSans-Italic.ttf"));
        fonts.Add(Path.Combine(FontDir, "NotoSans-SemiBoldItalic.ttf"));
        fonts.AddMonospace(Path.Combine(FontDir, "NotoSansMono-Regular.ttf"));
        fonts.DiscoverFallbacks = false;
        return fonts;
    }

    private static bool Same(RgbaImage actual, RgbaImage expected) => actual.Pixels.SequenceEqual(expected.Pixels);

    // A folder with a fontconfig file naming a font directory and a cache of its own.
    private sealed class FontFolder : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("cushtyui-fonts-").FullName;

        public FontFolder()
        {
            Directory.CreateDirectory(Path.Combine(_root, "fonts"));
            Directory.CreateDirectory(Path.Combine(_root, "cache"));
            File.WriteAllText(Path.Combine(_root, "fonts.conf"),
                $"<fontconfig><dir>{_root}/fonts</dir><cachedir>{_root}/cache</cachedir></fontconfig>");
        }

        public FontLibrary Library()
        {
            FontLibrary fonts = UiFonts();
            fonts.UseFontConfig(Path.Combine(_root, "fonts.conf"));
            return fonts;
        }

        // Copies the Hebrew font into the font directory, a second and more after the configuration was loaded.
        public void Install()
        {
            Thread.Sleep(FontConfigResolution);
            string font = Path.Combine(FontDir, "NotoSansHebrew.ttf");
            File.Copy(font, Path.Combine(_root, "fonts", "NotoSansHebrew.ttf"));
        }

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}

internal sealed class HebrewPage : App
{
    protected override void Render()
    {
        Text(Hebrew);
    }

    private const string Hebrew = "שלום עולם";
}
