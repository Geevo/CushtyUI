// Gallery: every control gpu-cs has, in every state, and apps built from them.
//
//   (no args)                      interactive
//   --shot <dir> [2x]              the finished pages in light and dark, as PNGs in <dir>
//   --check                        the search keys: Ctrl+K, type, Enter opens the page, Escape clears
//   GALLERY_PAGE=Text              start on a page

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Text.FreeType;

UiFontFiles fonts = new()
{
    Regular = Path.Combine(AppContext.BaseDirectory, "Fonts", "Inter-Regular.ttf"),
    Bold = Path.Combine(AppContext.BaseDirectory, "Fonts", "Inter-SemiBold.ttf"),
};

// Both run headless, a developer tool, which asking for counts as turning on; -p:GpuCsDevTools=false leaves it out.
if (args.Length > 0 && args[0] is "--check" or "--shot")
{
    if (!DevTools.IsEnabled)
    {
        Console.Error.WriteLine(DevTools.NotInThisBuild);
        return 2;
    }
    if (args[0] == "--check")
        return GalleryShot.Check(fonts);
    if (args.Length > 1)
        return GalleryShot.Run(args[1], Array.IndexOf(args, "2x") > 1 ? 2 : 1, fonts);
}

return DesktopHost.Run(new GalleryApp(Environment.GetEnvironmentVariable("GALLERY_PAGE") is { } gp ? Enum.Parse<Page>(gp) : Page.Home), new DesktopOptions
{
    Title = "gpu-cs · Gallery",
    Width = GalleryApp.Width,
    Height = GalleryApp.Height,
    MinWidth = 1000,
    MinHeight = 640,
    Frame = WindowFrame.Custom,
    Fonts = fonts,
    AddFonts = GalleryFonts.Add,
});

public static class GalleryShot
{
    public static int Run(string dir, float scale, UiFontFiles files)
    {
        Directory.CreateDirectory(dir);
        using FontLibrary fonts = FontLibrary.CreateDefault(files) ?? throw new InvalidOperationException("No fonts.");
        GalleryFonts.Add(fonts);
        foreach (Page page in (Page[])[Page.Home, Page.Text, Page.Buttons, Page.Fields, Page.Rich, Page.Lists, Page.Layout, Page.Menus, Page.Dialogs, Page.Drawing, Page.Motion, Page.Drag, Page.Custom, Page.Board, Page.Inbox, Page.Files, Page.Editor])
            for (int mode = 0; mode < 2; mode++)
            {
                var app = new GalleryApp(page, mode);
                using var host = new HeadlessHost(app, new HeadlessOptions { Width = GalleryApp.Width, Height = GalleryApp.Height, Scale = scale, Fonts = fonts });
                host.Settle();
                string path = Path.Combine(dir, $"{page.ToString().ToLowerInvariant()}-{(mode == 0 ? "light" : "dark")}.png");
                Png.Save(host.Capture(), path);
                Console.WriteLine($"wrote {path}");
            }
        return 0;
    }

    // Ctrl+K, type, Enter: the search opens the first page that matches; Escape clears it.
    public static int Check(UiFontFiles files)
    {
        using FontLibrary fonts = FontLibrary.CreateDefault(files) ?? throw new InvalidOperationException("No fonts.");
        GalleryFonts.Add(fonts);
        var app = new GalleryApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = GalleryApp.Width, Height = GalleryApp.Height, Fonts = fonts });
        host.Settle();
        host.Key('k', GpuCs.Platform.KeyModifiers.Ctrl);
        host.Settle();
        Console.WriteLine($"focused: {host.Focused?.Name}");
        host.Type("drag");
        host.Settle();
        host.Key(GpuCs.Platform.Keys.Enter);
        host.Settle();
        Console.WriteLine($"page: {app.CurrentPage}, focused: {host.Focused?.Name} {host.Focused?.Role}");
        host.Type("xyz");
        host.Settle();
        Console.WriteLine($"typed, focused: {host.Focused?.Name} {host.Focused?.Role} value {host.Focused?.Value}");
        host.Key(GpuCs.Platform.Keys.Escape);
        host.Settle();
        Console.WriteLine($"after escape: focused {host.Focused?.Name}, holds '{host.Focused?.Value}'");
        host.Key(GpuCs.Platform.Keys.Escape);
        host.Settle();
        Console.WriteLine($"after second escape: focused '{host.Focused?.Name}', page {app.CurrentPage}");
        return app.CurrentPage == Page.Drag ? 0 : 1;
    }
}
