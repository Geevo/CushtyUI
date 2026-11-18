using System.Diagnostics;
using System.Text.RegularExpressions;

namespace GpuCs.Tests;

// A fast resize on Wayland, in a nested KWin of its own: eng/wayland-resize.sh drags the Gallery's right edge out and
// back three times in 4 ms steps with the protocol traced, and counts the commits whose buffer the compositor showed
// at another size. SDL sets the window's wp_viewport to the new size when it acks a configure, before a frame of that
// size exists, so a frame drawn at the old size was stretched: 24% of commits on NVIDIA and 30% on lavapipe before
// the render thread set the viewport to each frame's own size (Sdl3Window.BeforePresent). And how long a size takes
// to reach the screen, which is what a person sees: the window's edge trailing the pointer.
public partial class WaylandResizeTests
{
    [GeneratedRegex(@"(\d+) commits with a buffer, (\d+) stretched")]
    private static partial Regex Counted();

    [GeneratedRegex(@"sizes: median ([\d.]+) ms")]
    private static partial Regex Lag();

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

        string printed = await Drag(root!, gallery, paced: false);
        Match m = Counted().Match(printed);
        if (!m.Success || int.Parse(m.Groups[1].Value) < 5) Skip.Test("the window didn't come up in the nested KWin: " + printed.Trim());
        await Assert.That(int.Parse(m.Groups[2].Value)).IsEqualTo(0).Because(printed.Trim());

        // A new size starts a frame at once rather than at the refresh after the frame in flight: a median of 24 to
        // 28 ms from configure to a frame of that size paced, 9 ms unpaced, in the nested KWin at 60 Hz alone, and 19
        // ms unpaced under the full suite's load, so the same drag paced (GPUCS_PACE_RESIZES=1) is the yardstick.
        string pacedPrinted = await Drag(root!, gallery, paced: true);
        double unpaced = Median(printed), paced = Median(pacedPrinted);
        await Assert.That(unpaced).IsLessThan(paced - 5).Because($"unpaced: {printed.Trim()}\npaced: {pacedPrinted.Trim()}");
    }

    private static double Median(string printed)
    {
        Match lag = Lag().Match(printed);
        return lag.Success ? double.Parse(lag.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : double.NaN;
    }

    private static async Task<string> Drag(string root, string gallery, bool paced)
    {
        string output = Path.Combine(Path.GetTempPath(), "gpucs-resize-" + Environment.ProcessId);
        Directory.CreateDirectory(output);
        try
        {
            var psi = new ProcessStartInfo(Path.Combine(root, "eng/wayland-resize.sh"), ["dotnet", gallery])
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            };
            psi.Environment["OUT"] = output;
            psi.Environment["WAIT"] = "8";
            psi.Environment["GPUCS_PACE_RESIZES"] = paced ? "1" : "0";
            using var run = Process.Start(psi)!;
            string printed = await run.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(150));
            await run.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            return printed;
        }
        finally
        {
            try { Directory.Delete(output, recursive: true); } catch (IOException) { }
        }
    }

    private static bool OnPath(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Any(d => File.Exists(Path.Combine(d, name)));
}
