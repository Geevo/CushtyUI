// Gallery: every control CushtyUI has, in every state, and apps built from them.
//
//   (no args)                      interactive
//   --shot <dir> [2x]              the finished pages in light and dark, as PNGs in <dir>
//   --check                        the search keys: Ctrl+K, type, Enter opens the page, Escape clears
//   GALLERY_PAGE=Text              start on a page

using CushtyUI;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Imaging;
using CushtyUI.Platform;
using CushtyUI.Text.FreeType;

UiFontFiles fonts = new()
{
    Regular = Path.Combine(AppContext.BaseDirectory, "Fonts", "Inter-Regular.ttf"),
    Bold = Path.Combine(AppContext.BaseDirectory, "Fonts", "Inter-SemiBold.ttf"),
};

// Both run headless, a developer tool, which asking for counts as turning on; -p:CushtyDevTools=false leaves it out.
if (args.Length > 0 && args[0] is "--check" or "--shot")
{
    if (!DevTools.IsEnabled)
    {
        Console.Error.WriteLine(DevTools.NotInThisBuild);
        return 2;
    }

    if (args[0] == "--check")
    {
        return GalleryShot.Check(fonts);
    }

    if (args.Length > 1)
    {
        float scale = Array.IndexOf(args, "2x") > 1 ? 2 : 1;
        return GalleryShot.Run(args[1], scale, fonts);
    }
}

Screen startPage = Environment.GetEnvironmentVariable("GALLERY_PAGE") is { } pageName
    ? Enum.Parse<Screen>(pageName)
    : Screen.Home;
var window = new WindowOptions
{
    Title = "CushtyUI · Gallery",
    Width = GalleryApp.Width,
    Height = GalleryApp.Height,
    MinWidth = 760,
    MinHeight = 640,
    Frame = WindowFrame.Custom,
};
return DesktopHost.Run(new GalleryApp(startPage), window, new DesktopOptions
{
    Fonts = fonts,
    AddFonts = GalleryFonts.Add,
    Icon = Logo(),
});

static byte[] Logo()
{
    using Stream logo = typeof(GalleryApp).Assembly.GetManifestResourceStream("logo.svg")!;
    byte[] bytes = new byte[logo.Length];
    logo.ReadExactly(bytes);
    return bytes;
}

public static class GalleryShot
{
    public static int Run(string dir, float scale, UiFontFiles files)
    {
        Directory.CreateDirectory(dir);
        using FontLibrary fonts = FontLibrary.CreateDefault(files) ?? throw new InvalidOperationException("No fonts.");
        GalleryFonts.Add(fonts);
        foreach (Screen page in Enum.GetValues<Screen>())
        {
            for (int mode = 0; mode < 2; mode++)
            {
                var app = new GalleryApp(page, mode);
                var options = new HeadlessOptions
                {
                    Width = GalleryApp.Width,
                    Height = GalleryApp.Height,
                    Scale = scale,
                    Fonts = fonts,
                };
                using var host = new HeadlessHost(app, options);
                host.Settle();
                string modeName = mode == 0 ? "light" : "dark";
                string path = Path.Combine(dir, $"{page.ToString().ToLowerInvariant()}-{modeName}.png");
                Png.Save(host.Capture(), path);
                Console.WriteLine($"wrote {path}");
            }
        }

        return 0;
    }

    // Ctrl+K, type, Enter: the search opens the first page that matches; Escape clears it.
    public static int Check(UiFontFiles files)
    {
        using FontLibrary fonts = FontLibrary.CreateDefault(files) ?? throw new InvalidOperationException("No fonts.");
        GalleryFonts.Add(fonts);
        var app = new GalleryApp();
        var options = new HeadlessOptions { Width = GalleryApp.Width, Height = GalleryApp.Height, Fonts = fonts };
        using var host = new HeadlessHost(app, options);
        host.Settle();
        host.Key('k', CushtyUI.Platform.KeyModifiers.Ctrl);
        host.Settle();
        Console.WriteLine($"focused: {host.Focused?.Name}");
        host.Type("drag");
        host.Settle();
        host.Key(CushtyUI.Platform.Keys.Enter);
        host.Settle();
        Console.WriteLine($"page: {app.CurrentPage}, focused: {host.Focused?.Name} {host.Focused?.Role}");
        host.Type("xyz");
        host.Settle();
        Console.WriteLine($"typed, focused: {host.Focused?.Name} {host.Focused?.Role} value {host.Focused?.Value}");
        host.Key(CushtyUI.Platform.Keys.Escape);
        host.Settle();
        Console.WriteLine($"after escape: focused {host.Focused?.Name}, holds '{host.Focused?.Value}'");
        host.Key(CushtyUI.Platform.Keys.Escape);
        host.Settle();
        Console.WriteLine($"after second escape: focused '{host.Focused?.Name}', page {app.CurrentPage}");
        return app.CurrentPage == Screen.Drag ? 0 : 1;
    }
}
