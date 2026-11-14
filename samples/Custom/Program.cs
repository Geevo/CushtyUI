// Make your own: a sample (the app is in CustomApp.cs).
//
//   (no args)                                           interactive
//   --shot <file.png> [light] [2x] [dragging|loading]   a screenshot: mid-drag with the drop line, or loading

using Custom;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Text.FreeType;
using GpuCs.UI;

if (args.Length > 1 && args[0] == "--shot")
{
    string mode = Array.IndexOf(args, "dragging") > 1 ? "dragging" : Array.IndexOf(args, "loading") > 1 ? "loading" : "";
    return CustomShot.Run(args[1], Array.IndexOf(args, "light") > 1, Array.IndexOf(args, "2x") > 1 ? 2 : 1, mode);
}

return DesktopHost.Run(new CustomApp(), new DesktopOptions { Title = "gpu-cs · Make your own", Width = CustomApp.Width, Height = CustomApp.Height });

public static class CustomShot
{
    public static int Run(string path, bool light, float scale, string mode)
    {
        using FontLibrary fonts = FontLibrary.CreateDefault() ?? throw new InvalidOperationException("No fonts.");
        var app = new CustomApp { Theme = light ? Theme.Light : Theme.Dark, LoadDelay = 60_000 };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = CustomApp.Width, Height = CustomApp.Height, Scale = scale, Fonts = fonts });
        CustomPose.Apply(host, mode);
        Png.Save(host.Capture(), path);
        Console.WriteLine($"wrote {path}");
        return 0;
    }
}
