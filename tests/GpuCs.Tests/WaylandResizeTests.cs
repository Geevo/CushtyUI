using System.Diagnostics;
using System.Text.RegularExpressions;

namespace GpuCs.Tests;

// A fast resize on Wayland, in a nested KWin of its own: eng/wayland-resize.sh drags the Gallery's right edge out and
// back three times in 4 ms steps with the protocol traced, and counts the commits whose buffer the compositor showed
// at another size. SDL sets the window's wp_viewport to the new size when it acks a configure, before a frame of that
// size exists, so a frame drawn at the old size was stretched: 24% of commits on NVIDIA and 30% on lavapipe before
// the render thread set the viewport to each frame's own size (Sdl3Window.BeforePresent).
public partial class WaylandResizeTests
{
    [GeneratedRegex(@"(\d+) commits with a buffer, (\d+) stretched")]
    private static partial Regex Counted();

    [Test, NotInParallel("nested-kwin")]
    public async Task AFastResizeOnWaylandStretchesNoFrame()
    {
        if (!OperatingSystem.IsLinux()) Skip.Test("Wayland only");
        string? root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "GpuCs.slnx"))) root = Path.GetDirectoryName(root);
        if (root == null) Skip.Test("not run from the repository");
        string gallery = Path.Combine(root!, "samples/Gallery/bin/Release/net10.0/Gallery.dll");
        if (!File.Exists(gallery)) Skip.Test("the Release Gallery isn't built");
        if (!OnPath("kwin_wayland") || !OnPath("dbus-run-session") || !OnPath("python3")) Skip.Test("needs kwin_wayland, dbus-run-session and python3");

        string output = Path.Combine(Path.GetTempPath(), "gpucs-resize-" + Environment.ProcessId);
        Directory.CreateDirectory(output);
        try
        {
            var psi = new ProcessStartInfo(Path.Combine(root!, "eng/wayland-resize.sh"), ["dotnet", gallery])
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            };
            psi.Environment["OUT"] = output;
            psi.Environment["WAIT"] = "8";
            using var run = Process.Start(psi)!;
            string printed = await run.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(150));
            await run.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Match m = Counted().Match(printed);
            if (!m.Success || int.Parse(m.Groups[1].Value) < 5) Skip.Test("the window didn't come up in the nested KWin: " + printed.Trim());
            await Assert.That(int.Parse(m.Groups[2].Value)).IsEqualTo(0).Because(printed.Trim());
        }
        finally
        {
            try { Directory.Delete(output, recursive: true); } catch (IOException) { }
        }
    }

    private static bool OnPath(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Any(d => File.Exists(Path.Combine(d, name)));
}
