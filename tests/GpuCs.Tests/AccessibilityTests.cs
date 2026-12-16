using System.Diagnostics;
using GpuCs.Hosting;
using GpuCs.Platform.AtSpi;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public class AccessibilityTests
{
    [Test]
    public async Task TextOffsetsCountCodePoints()
    {
        const string Sample = "a😀b";
        await Assert.That(AtSpiBridge.CodePoints(Sample, Sample.Length)).IsEqualTo(3);
        await Assert.That(AtSpiBridge.CodePoints(Sample, 3)).IsEqualTo(2);
        await Assert.That(AtSpiBridge.Utf16(Sample, 2)).IsEqualTo(3);
        await Assert.That(AtSpiBridge.Utf16(Sample, 9)).IsEqualTo(Sample.Length);
    }

    /// <summary>
    /// The settings app on the real accessibility bus, read and driven from another process through libatspi
    /// (as Orca does): every control by role and name, actions, values, text editing, a menu, hit testing, and
    /// the events a screen reader follows. Skipped where there is no AT-SPI bus or no Python with Atspi.
    /// </summary>
    /// <summary>
    /// Runs AtSpiCheck.py in <paramref name="mode"/> against the app in <paramref name="host"/> on the real
    /// accessibility bus, pumping the app thread while the client works. Skips the test where there is no bus or no
    /// Python.
    /// </summary>
    internal static (int Code, string Log) RunAtSpi(HeadlessHost host, string mode,
        Action<HeadlessHost>? step = null, double seconds = 30)
    {
        var (code, log, _, _) = RunAtSpiCheck(host, mode, step, seconds);
        return (code, log);
    }

    // step runs on the app thread between pumps, for what the client can't do itself (a key press).
    private static (int Code, string Log, AtSpiBridge Bridge, bool ListenedBefore) RunAtSpiCheck(HeadlessHost host,
        string mode, Action<HeadlessHost>? step = null, double seconds = 30)
    {
        host.Settle();
        AtSpiBridge bridge = host.AccessibilityBridge
            ?? throw new InvalidOperationException("GPUCS_ACCESSIBILITY=0 turned the bridge off");
        var clock = Stopwatch.StartNew();
        while (!bridge.Connected && bridge.Problem == null && clock.Elapsed.TotalSeconds < 10)
        {
            host.Pump();
            Thread.Sleep(1);
        }

        if (!bridge.Connected)
        {
            Skip.Test($"no accessibility bus: {bridge.Problem}");
        }

        bool listenedBefore = bridge.Listening; // a screen reader already running listens too
        string checkScript = Path.Combine(AppContext.BaseDirectory, "AtSpiCheck.py");
        var psi = new ProcessStartInfo("python3", ["-I", checkScript, bridge.BusName, mode])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        Process python;
        try
        {
            python = Process.Start(psi)!;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Skip.Test("no python3");
            throw;
        }

        var output = new System.Text.StringBuilder();
        python.OutputDataReceived += (_, args) =>
        {
            lock (output)
            {
                output.AppendLine(args.Data);
            }
        };
        python.ErrorDataReceived += (_, args) =>
        {
            lock (output)
            {
                output.AppendLine(args.Data);
            }
        };
        python.BeginOutputReadLine();
        python.BeginErrorReadLine();
        // The app thread: answer requests and let motion run while the client works.
        clock.Restart();
        while (!python.HasExited && clock.Elapsed.TotalSeconds < seconds)
        {
            host.Clock.Set(host.Now + 1.0 / 60);
            host.Pump();
            step?.Invoke(host);
            Thread.Sleep(1);
        }

        if (!python.HasExited)
        {
            python.Kill();
        }

        python.WaitForExit();
        string log;
        lock (output)
        {
            log = output.ToString();
        }

        if (python.ExitCode == 77)
        {
            Skip.Test(log.Trim());
        }

        return (python.ExitCode, log, bridge, listenedBefore);
    }

    /// <summary>
    /// The settings app on the real accessibility bus, read and driven from another process through libatspi
    /// (as Orca does): every control by role and name, actions, values, text editing, a menu, hit testing, and
    /// the events a screen reader follows. Skipped where there is no AT-SPI bus or no Python with Atspi.
    /// </summary>
    [Test, NotInParallel("atspi")] // AtSpiCheck.py finds the app by process, so one app on the bus at a time
    public async Task AScreenReaderCanReadAndDriveTheAppOverAtSpi()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("AT-SPI is Linux only");
        }

        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SettingsApp();
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 320, Height = 400, Fonts = fonts, Render = false, Accessibility = true });
        var (code, log, bridge, listenedBefore) = RunAtSpiCheck(host, "settings");
        var clock = Stopwatch.StartNew();

        await Assert.That(code).IsEqualTo(0).Because(log);
        await Assert.That(log)
            .Contains("check box 'Wi-Fi' [checkable checked enabled focusable sensitive showing visible]");
        await Assert.That(log).Contains(
            "entry 'Your name' [editable enabled focusable selectable-text sensitive showing single-line visible]");
        await Assert.That(app.Wifi).IsFalse();
        await Assert.That(app.Volume.Value).IsEqualTo(70f);
        await Assert.That(app.Name.Text.ToString()).IsEqualTo("Ada Lovelace");
        await Assert.That(app.Name.Caret).IsEqualTo(4);
        await Assert.That(app.Font).IsEqualTo(2);
        await Assert.That(log).Contains("event object:state-changed:checked 0 'Wi-Fi'");
        await Assert.That(log).Contains("event object:state-changed:focused 1 'Dark mode'");
        await Assert.That(log).Contains("event object:property-change:accessible-value 0 'Volume'");
        await Assert.That(log).Contains("event object:text-changed:insert 3 'Your name' ' Lovelace'");
        await Assert.That(log).Contains("event object:text-caret-moved 4 'Your name'");
        await Assert.That(log).Contains("event object:children-changed:add 0 'Font'");
        // The client left: the registry drops its listeners, and with no one else listening the app stops diffing.
        clock.Restart();
        while (bridge.Listening != listenedBefore && clock.Elapsed.TotalSeconds < 5)
        {
            host.Pump();
            Thread.Sleep(5);
        }

        await Assert.That(bridge.Listening).IsEqualTo(listenedBefore);
    }

    /// <summary>
    /// Labelled-by and described-by reach a screen reader as AT-SPI relations (both ways), and descriptions
    /// (from DescribedBy, Description or a tooltip) as the accessible description.
    /// </summary>
    [Test, NotInParallel("atspi")] // AtSpiCheck.py finds the app by process, so one app on the bus at a time
    public async Task NamesDescriptionsAndRelationsReachAScreenReader()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("AT-SPI is Linux only");
        }

        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(new NamingApp(),
            new HeadlessOptions { Width = 320, Height = 400, Fonts = fonts, Render = false, Accessibility = true });
        var (code, log, _, _) = RunAtSpiCheck(host, "naming");
        await Assert.That(code).IsEqualTo(0).Because(log);
        await Assert.That(log).Contains("OK");
    }

    /// <summary>
    /// Connected to the bus with no screen reader listening (the usual case on a desktop with accessibility on):
    /// the bridge costs the app thread nothing, on changes as on idle frames. (With one listening, a change costs
    /// about 2.4 KB to build and diff the view of this screen; idle frames stay at 0 B.)
    /// </summary>
    [Test, NotInParallel("atspi")] // AtSpiCheck.py finds the app by process, so one app on the bus at a time
    public async Task ABridgeWithNoListenersAllocatesNothingPerFrame()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("AT-SPI is Linux only");
        }

        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SettingsApp();
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 320, Height = 400, Fonts = fonts, Render = false, Accessibility = true });
        AtSpiBridge bridge = host.AccessibilityBridge
            ?? throw new InvalidOperationException("GPUCS_ACCESSIBILITY=0 turned the bridge off");
        var clock = Stopwatch.StartNew();
        while (!bridge.Connected && bridge.Problem == null && clock.Elapsed.TotalSeconds < 10)
        {
            host.Pump();
            Thread.Sleep(1);
        }

        if (!bridge.Connected)
        {
            Skip.Test($"no accessibility bus: {bridge.Problem}");
        }

        if (bridge.Listening)
        {
            Skip.Test("a screen reader is listening: changes are announced, which allocates");
        }

        host.Settle();
        SemanticNode wifi = host.Find("Wi-Fi", Role.Checkbox);
        float x = wifi.Bounds.X + 4, y = wifi.Bounds.Y + 4;
        long worst = 0;
        for (int round = 0; round < 6; round++)
        {
            long clicked = GC.GetAllocatedBytesForCurrentThread();
            host.Click(x, y); // a semantic change every round: a commit the bridge looks at
            if (round >= 2)
            {
                worst = Math.Max(worst, GC.GetAllocatedBytesForCurrentThread() - clicked);
            }

            for (int i = 0; i < 30; i++)
            {
                host.Clock.Set(host.Now + 1.0 / 60);
                long before = GC.GetAllocatedBytesForCurrentThread();
                host.Pump();
                if (round >= 2)
                {
                    worst = Math.Max(worst, GC.GetAllocatedBytesForCurrentThread() - before);
                }
            }
        }

        await Assert.That(app.Wifi).IsTrue();
        await Allocations.AssertNone(worst);
    }
}
