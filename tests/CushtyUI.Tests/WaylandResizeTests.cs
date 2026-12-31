using System.Diagnostics;
using System.Text.RegularExpressions;

namespace CushtyUI.Tests;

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

    [GeneratedRegex(@"(\d+) misplaced or stretched")]
    private static partial Regex Misplaced();

    [GeneratedRegex(@"KWin placed the window at (\d+) positions")]
    private static partial Regex Placed();

    [GeneratedRegex(@"KWin left the window at (\d+)x(\d+)")]
    private static partial Regex Left();

    [GeneratedRegex(@"the app ended with (\d+)")]
    private static partial Regex Ended();

    [GeneratedRegex(@"(\d+) windows configured, (\d+) drawn to before it")]
    private static partial Regex DrawnTo();

    [GeneratedRegex(@"second \d+: (\d+) renders")]
    private static partial Regex RendersASecond();

    [GeneratedRegex(@"(\d+) held")]
    private static partial Regex Held();

    // With its own Vulkan renderer the first frame was of the page's own size, KWin having given the window another as
    // it came up (the rule in the script, or any window that opens maximized or tiled): one misplaced, every time.
    [Test, NotInParallel("nested-kwin")]
    public async Task AFastResizeOnWaylandNeitherMovesNorStretchesTheWindow()
    {
        string printed = await Resize("drag");
        await Assert.That(int.Parse(Misplaced().Match(printed).Groups[1].Value)).IsEqualTo(0).Because(printed);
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
        // At the Gallery's minimum, 760, give or take a step KWin hadn't taken yet under the suite's load: not 916, the
        // minimum with the shadow's margin. The drag ends at 750.
        await Assert.That(int.Parse(left.Groups[1].Value)).IsBetween(760, 860).Because(printed);
        await Assert.That(int.Parse(left.Groups[2].Value)).IsEqualTo(640).Because(printed);
        await Assert.That(int.Parse(Placed().Match(printed).Groups[1].Value)).IsEqualTo(1).Because(printed);
    }

    // Three windows opened together, each drawing every frame, and Environment.Exit with all of them open. A frame
    // committed between SDL making a window's xdg_surface and the compositor configuring it ends the app's connection
    // (xdg_surface error 3), 2 of 5 times under load, and each child window was drawn to before it. And the driver's
    // exit handlers freed what the render threads were using: NVIDIA's crashed, 139, every time. Not with SDL_GPU,
    // which crashes in NVIDIA's driver (620.85.02) now and then with three windows drawing.
    [Test, NotInParallel("nested-kwin")]
    public async Task WindowsOpenedTogetherAreDrawnOnceConfiguredAndTheProcessExitsCleanly()
    {
        var settings = new Dictionary<string, string>
        {
            ["ACTION"] = "open",
            ["WAIT"] = "30",
            ["STRESS_WINDOWS"] = "3",
            ["CUSHTY_RENDERER"] = "vulkan",
        };
        string printed = await RunNested("samples/Stress/bin/Release/net10.0/Stress.dll", settings);
        Match drawn = DrawnTo().Match(printed);
        if (!drawn.Success || drawn.Groups[1].Value == "0")
        {
            Skip.Test("no window came up in the nested KWin: " + printed);
        }

        await Assert.That(drawn.Value).IsEqualTo("3 windows configured, 0 drawn to before it").Because(printed);
        await Assert.That(Ended().Match(printed).Groups[1].Value).IsEqualTo("0").Because(printed);
    }

    // A page rendering every frame, minimised for three seconds and shown again. On X11 it went on at 60 a second
    // minimised: the window's state said it was, and nothing told the app. And with OpenGL ES on Wayland, whose swap
    // waits for nothing, 3,700 to 5,500 a second were drawn once the compositor needed a frame a refresh ahead.
    [Test, NotInParallel("nested-kwin")]
    [Arguments("vulkan", false)]
    [Arguments("gles", false)]
    [Arguments("vulkan", true)]
    [Arguments("gles", true)]
    public async Task AMinimisedWindowDrawsNothingAndAShownOneAFrameARefresh(string renderer, bool x11)
    {
        var settings = new Dictionary<string, string>
        {
            ["ACTION"] = "minimise",
            ["STRESS_RENDERS"] = "9",
            ["CUSHTY_RENDERER"] = renderer,
            ["XWAYLAND"] = x11 ? "1" : "",
        };
        string printed = await RunNested("samples/Stress/bin/Release/net10.0/Stress.dll", settings);
        int[] renders = [.. RendersASecond().Matches(printed).Select(second => int.Parse(second.Groups[1].Value))];
        if (renders.Length < 9)
        {
            Skip.Test("the window didn't come up in the nested KWin: " + printed);
        }

        const int Refreshes = 60; // the nested KWin's
        await Assert.That(renders.Max()).IsLessThan(Refreshes * 3 / 2).Because(printed);
        await Assert.That(renders.Count(second => second < 5)).IsGreaterThanOrEqualTo(2).Because(printed);
        await Assert.That(renders[^1]).IsGreaterThan(Refreshes / 4).Because(printed); // drawn again once shown

        // Only where presenting doesn't wait is a frame held for the answer to the last: held as well, Vulkan drew half
        // of what a 240 Hz screen shows where the compositor named no refresh.
        if (!x11)
        {
            Match held = Held().Match(printed);
            await Assert.That(held.Success).IsTrue().Because(printed);
            await Assert.That(held.Groups[1].Value != "0").IsEqualTo(renderer == "gles").Because(printed);
        }
    }

    private static async Task<string> Resize(string action)
    {
        var settings = new Dictionary<string, string>
        {
            ["ACTION"] = action,
            ["WAIT"] = "8",
            ["CUSHTY_RENDERER"] = "vulkan",
        };
        string printed = await RunNested("samples/Gallery/bin/Release/net10.0/Gallery.dll", settings);
        Match counted = Counted().Match(printed), placed = Placed().Match(printed);
        bool cameUp = counted.Success && int.Parse(counted.Groups[1].Value) >= 5;
        bool scriptRan = placed.Success && int.Parse(placed.Groups[1].Value) != 0;
        if (!cameUp)
        {
            Skip.Test("the window didn't come up in the nested KWin: " + printed);
        }

        // KWin's script missed CushtyUI's own Wayland window, which sent no app_id, and the test was skipped.
        await Assert.That(scriptRan).IsTrue().Because("KWin's script found no window: " + printed);

        return printed;
    }

    internal static async Task<string> RunNested(string sample, Dictionary<string, string> settings)
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("Wayland only");
        }

        string? root = Repository.Root;

        if (root == null)
        {
            Skip.Test("not run from the repository");
        }

        string app = Path.Combine(root!, sample);
        if (!File.Exists(app))
        {
            Skip.Test("not built: " + sample);
        }

        if (!OnPath("kwin_wayland") || !OnPath("dbus-run-session") || !OnPath("dbus-send") || !OnPath("dotnet"))
        {
            Skip.Test("needs kwin_wayland, dbus-run-session, dbus-send and dotnet");
        }

        string output = Path.Combine(Path.GetTempPath(), "cushtyui-resize-" + Environment.ProcessId);
        Directory.CreateDirectory(output);
        try
        {
            var psi = new ProcessStartInfo(Path.Combine(root!, "eng/wayland-resize.sh"), ["dotnet", app])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.Environment["OUT"] = output;
            foreach ((string name, string value) in settings)
            {
                psi.Environment[name] = value;
            }

            using var run = Process.Start(psi)!;
            string printed = await run.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(150));
            await run.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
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
