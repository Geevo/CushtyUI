using System.Diagnostics;
using System.Text.RegularExpressions;

namespace GpuCs.Tests;

// A fast resize on Wayland, in a nested KWin of its own: eng/wayland-resize.sh drags the Gallery's right edge out and
// back three times in 4 ms steps with the protocol traced, and a KWin script logs where KWin puts the window. The
// window was seen to jump sideways for a couple of frames dragging the right edge in and out fast; KWin moved it 78 px
// left for a frame as a drag began. Two causes: SDL gave xdg_toplevel the surface's minimum, the shadow margin
// included, so a window made to go down to 1000 px was grown to 1156 as the drag began, and the window geometry was
// sent as each configure came, so the next commit, a frame drawn for the old size, carried the new one. And SDL's
// wp_viewport, set to the new size at the same moment, stretched that frame.
public partial class WaylandResizeTests
{
    [GeneratedRegex(@"(\d+) commits with a buffer, (\d+) stretched")]
    private static partial Regex Counted();

    [GeneratedRegex(@"KWin placed the window at (\d+) positions")]
    private static partial Regex Placed();

    [GeneratedRegex(@"KWin left the window at (\d+)x(\d+)")]
    private static partial Regex Left();

    [Test, NotInParallel("nested-kwin")]
    public async Task AFastResizeOnWaylandNeitherMovesNorStretchesTheWindow()
    {
        string printed = await Resize("drag");
        Match counted = Counted().Match(printed), placed = Placed().Match(printed);
        await Assert.That(int.Parse(counted.Groups[2].Value)).IsEqualTo(0).Because(printed);
        await Assert.That(int.Parse(placed.Groups[1].Value)).IsEqualTo(1).Because(printed);
    }

    // Dragging the edge to the minimum width, the window jumped back to a wider one. SDL
    // sends xdg_toplevel its minimum again from its frame callback before each ack, and it had the surface's, 1156
    // for the Gallery's 1000, which KWin read as the window's; ended at 1156x640 without the fix.
    [Test, NotInParallel("nested-kwin")]
    public async Task DraggingPastTheMinimumWidthLeavesTheWindowAtIt()
    {
        string printed = await Resize("min");
        Match left = Left().Match(printed);
        await Assert.That(left.Success).IsTrue().Because(printed);
        // At the minimum, give or take a step KWin hadn't taken yet under the suite's load (1020 once): not 1156.
        await Assert.That(int.Parse(left.Groups[1].Value)).IsBetween(1000, 1100).Because(printed);
        await Assert.That(int.Parse(left.Groups[2].Value)).IsEqualTo(640).Because(printed);
        await Assert.That(int.Parse(Placed().Match(printed).Groups[1].Value)).IsEqualTo(1).Because(printed);
    }

    private static async Task<string> Resize(string action)
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("Wayland only");
        }

        string? root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "GpuCs.slnx")))
        {
            root = Path.GetDirectoryName(root);
        }

        if (root == null)
        {
            Skip.Test("not run from the repository");
        }

        string gallery = Path.Combine(root!, "samples/Gallery/bin/Release/net10.0/Gallery.dll");
        if (!File.Exists(gallery))
        {
            Skip.Test("the Release Gallery isn't built");
        }

        if (!OnPath("kwin_wayland") || !OnPath("dbus-run-session") || !OnPath("dbus-send") || !OnPath("python3"))
        {
            Skip.Test("needs kwin_wayland, dbus-run-session, dbus-send and python3");
        }

        string output = Path.Combine(Path.GetTempPath(), "gpucs-resize-" + Environment.ProcessId);
        Directory.CreateDirectory(output);
        try
        {
            var psi = new ProcessStartInfo(Path.Combine(root!, "eng/wayland-resize.sh"), ["dotnet", gallery])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.Environment["OUT"] = output;
            psi.Environment["WAIT"] = "8";
            psi.Environment["ACTION"] = action;
            using var run = Process.Start(psi)!;
            string printed = await run.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(150));
            await run.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Match counted = Counted().Match(printed), placed = Placed().Match(printed);
            bool cameUp = counted.Success && int.Parse(counted.Groups[1].Value) >= 5;
            bool scriptRan = placed.Success && int.Parse(placed.Groups[1].Value) != 0;
            if (!cameUp || !scriptRan)
            {
                Skip.Test("the window didn't come up in the nested KWin, or KWin's script didn't run: "
                    + printed.Trim());
            }

            return printed.Trim();
        }
        finally
        {
            try
            {
                Directory.Delete(output, recursive: true);
            }
            catch (IOException) { }
        }
    }

    private static bool OnPath(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(':')
            .Any(directory => File.Exists(Path.Combine(directory, name)));
}
