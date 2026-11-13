using System.Diagnostics;
using GpuCs.Desktop;
using GpuCs.Platform.AtSpi;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public class AccessibilityTests
{
    [Test]
    public async Task TextOffsetsCountCodePoints()
    {
        const string s = "a😀b";
        await Assert.That(AtSpiBridge.CodePoints(s, s.Length)).IsEqualTo(3);
        await Assert.That(AtSpiBridge.CodePoints(s, 3)).IsEqualTo(2);
        await Assert.That(AtSpiBridge.Utf16(s, 2)).IsEqualTo(3);
        await Assert.That(AtSpiBridge.Utf16(s, 9)).IsEqualTo(s.Length);
    }

    /// <summary>
    /// The settings app on the real accessibility bus, read and driven from another process through libatspi
    /// (as Orca does): every control by role and name, actions, values, text editing, a menu, hit testing, and
    /// the events a screen reader follows. Skipped where there is no AT-SPI bus or no Python with Atspi.
    /// </summary>
    [Test]
    public async Task AScreenReaderCanReadAndDriveTheAppOverAtSpi()
    {
        if (!OperatingSystem.IsLinux()) Skip.Test("AT-SPI is Linux only");
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SettingsApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 320, Height = 400, Fonts = fonts, Render = false, Accessibility = true });
        host.Settle();
        AtSpiBridge bridge = host.AccessibilityBridge ?? throw new InvalidOperationException("GPUCS_ACCESSIBILITY=0 turned the bridge off");
        var clock = Stopwatch.StartNew();
        while (!bridge.Connected && bridge.Problem == null && clock.Elapsed.TotalSeconds < 10) { host.Pump(); Thread.Sleep(1); }
        if (!bridge.Connected) Skip.Test($"no accessibility bus: {bridge.Problem}");

        bool listenedBefore = bridge.Listening; // a screen reader already running listens too
        var psi = new ProcessStartInfo("python3", ["-I", Path.Combine(AppContext.BaseDirectory, "AtSpiCheck.py"), bridge.BusName])
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        Process python;
        try { python = Process.Start(psi)!; }
        catch (System.ComponentModel.Win32Exception) { Skip.Test("no python3"); return; }
        var output = new System.Text.StringBuilder();
        python.OutputDataReceived += (_, e) => { lock (output) output.AppendLine(e.Data); };
        python.ErrorDataReceived += (_, e) => { lock (output) output.AppendLine(e.Data); };
        python.BeginOutputReadLine();
        python.BeginErrorReadLine();
        // The app thread: answer requests and let motion run while the client works.
        clock.Restart();
        while (!python.HasExited && clock.Elapsed.TotalSeconds < 30)
        {
            host.Clock.Set(host.Now + 1.0 / 60);
            host.Pump();
            Thread.Sleep(1);
        }
        if (!python.HasExited) python.Kill();
        python.WaitForExit();
        string log;
        lock (output) log = output.ToString();
        if (python.ExitCode == 77) Skip.Test(log.Trim());

        await Assert.That(python.ExitCode).IsEqualTo(0).Because(log);
        await Assert.That(log).Contains("check box 'Wi-Fi' [checkable checked enabled focusable sensitive showing visible]");
        await Assert.That(log).Contains("entry 'Your name' [editable enabled focusable selectable-text sensitive showing single-line visible]");
        await Assert.That(app.WiFi).IsFalse();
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
        while (bridge.Listening != listenedBefore && clock.Elapsed.TotalSeconds < 5) { host.Pump(); Thread.Sleep(5); }
        await Assert.That(bridge.Listening).IsEqualTo(listenedBefore);
    }

    /// <summary>
    /// Connected to the bus with no screen reader listening (the usual case on a desktop with accessibility on):
    /// the bridge costs the app thread nothing, on changes as on idle frames. (With one listening, a change costs
    /// about 2.4 KB to build and diff the view of this screen; idle frames stay at 0 B.)
    /// </summary>
    [Test]
    public async Task ABridgeWithNoListenersAllocatesNothingPerFrame()
    {
        if (!OperatingSystem.IsLinux()) Skip.Test("AT-SPI is Linux only");
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SettingsApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 320, Height = 400, Fonts = fonts, Render = false, Accessibility = true });
        AtSpiBridge bridge = host.AccessibilityBridge ?? throw new InvalidOperationException("GPUCS_ACCESSIBILITY=0 turned the bridge off");
        var clock = Stopwatch.StartNew();
        while (!bridge.Connected && bridge.Problem == null && clock.Elapsed.TotalSeconds < 10) { host.Pump(); Thread.Sleep(1); }
        if (!bridge.Connected) Skip.Test($"no accessibility bus: {bridge.Problem}");
        if (bridge.Listening) Skip.Test("a screen reader is listening: changes are announced, which allocates");
        host.Settle();
        SemanticNode wifi = host.Find("Wi-Fi", Role.Checkbox);
        float x = wifi.Bounds.X + 4, y = wifi.Bounds.Y + 4;
        long worst = 0;
        for (int round = 0; round < 6; round++)
        {
            long clicked = GC.GetAllocatedBytesForCurrentThread();
            host.Click(x, y); // a semantic change every round: a commit the bridge looks at
            if (round >= 2) worst = Math.Max(worst, GC.GetAllocatedBytesForCurrentThread() - clicked);
            for (int i = 0; i < 30; i++)
            {
                host.Clock.Set(host.Now + 1.0 / 60);
                long before = GC.GetAllocatedBytesForCurrentThread();
                host.Pump();
                if (round >= 2) worst = Math.Max(worst, GC.GetAllocatedBytesForCurrentThread() - before);
            }
        }
        await Assert.That(app.WiFi).IsTrue();
        await Allocations.AssertNone(worst);
    }
}
