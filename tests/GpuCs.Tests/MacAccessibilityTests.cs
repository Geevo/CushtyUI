using System.Diagnostics;
using System.Runtime.Versioning;
using GpuCs.Hosting;
using GpuCs.Platform.Cocoa;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

// NSAccessibility: the bridge's element objects read and driven as AppKit's accessibility server reads them, by
// message, over a headless app; and the Gallery read and driven from another process through the Mac's
// accessibility API, as VoiceOver does (AxCheck.swift).
[NotInParallel("cocoa-accessibility")] // one bridge answers in a process
public class MacAccessibilityTests
{
    private static readonly string ClientScript = Path.Combine(AppContext.BaseDirectory, "AxCheck.swift");

    [SupportedOSPlatform("macos")]
    private static string Text(nint element, string selector) =>
        Objc.Text(Objc.Send(element, Objc.Sel(selector)));

    // An element's id in the tree the bridge reads, the windows' own, numbered apart from a host's.
    [SupportedOSPlatform("macos")]
    private static int IdOf(CocoaAccessibilityBridge bridge, string name, Role role) =>
        Array.Find(bridge.Current.Nodes, node => node.Name == name && node.Role == role)!.VisualId;

    [SupportedOSPlatform("macos")]
    private static double Number(nint element, string selector) =>
        Objc.SendDouble(Objc.Send(element, Objc.Sel(selector)), Objc.Sel("doubleValue"));

    [SupportedOSPlatform("macos")]
    private static bool Allowed(nint element, string selector) =>
        Objc.SendBool(element, Objc.Sel("isAccessibilitySelectorAllowed:"), Objc.Sel(selector));

    [Test]
    public async Task EachElementSaysItsRoleNameValueAndActions()
    {
        if (!OperatingSystem.IsMacOS())
        {
            Skip.Test("NSAccessibility is the Mac's");
            return;
        }

        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SettingsApp();
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 320, Height = 400, Fonts = fonts, Render = false });
        host.Settle();
        using var bridge = new CocoaAccessibilityBridge(
            (ISemanticTree)host.WindowActions, host.WindowActions, null, static () => { });
        bridge.Attach();
        nint pool = Objc.PoolPush();
        try
        {
            CocoaAccessibilityBridge.Snapshot snapshot = bridge.Current;
            nint wifi = bridge.ElementFor(IdOf(bridge, "Wi-Fi", Role.Checkbox));
            nint dark = bridge.ElementFor(IdOf(bridge, "Dark mode", Role.Switch));
            nint volume = bridge.ElementFor(IdOf(bridge, "Volume", Role.Slider));
            nint name = bridge.ElementFor(IdOf(bridge, "Your name", Role.TextField));
            nint title = bridge.ElementFor(IdOf(bridge, "Settings", Role.Text));

            await Assert.That(Text(wifi, "accessibilityRole")).IsEqualTo("AXCheckBox");
            await Assert.That(Text(wifi, "accessibilityLabel")).IsEqualTo("Wi-Fi");
            await Assert.That(Text(wifi, "accessibilityRoleDescription")).IsNotEmpty();
            await Assert.That(Number(wifi, "accessibilityValue")).IsEqualTo(1);
            await Assert.That(Text(dark, "accessibilitySubrole")).IsEqualTo("AXSwitch");
            await Assert.That(Text(volume, "accessibilityRole")).IsEqualTo("AXSlider");
            await Assert.That(Number(volume, "accessibilityValue")).IsEqualTo(35);
            await Assert.That(Number(volume, "accessibilityMaxValue")).IsEqualTo(100);
            await Assert.That(Text(name, "accessibilityRole")).IsEqualTo("AXTextField");
            await Assert.That(Text(title, "accessibilityRole")).IsEqualTo("AXStaticText");
            await Assert.That(Text(title, "accessibilityValue")).IsEqualTo("Settings");

            // Each takes what its role does, and nothing else.
            await Assert.That(Allowed(wifi, "accessibilityPerformPress")).IsTrue();
            await Assert.That(Allowed(title, "accessibilityPerformPress")).IsFalse();
            await Assert.That(Allowed(volume, "accessibilityPerformIncrement")).IsTrue();
            await Assert.That(Allowed(wifi, "accessibilityPerformIncrement")).IsFalse();
            await Assert.That(Allowed(name, "setAccessibilityValue:")).IsTrue();
            await Assert.That(Allowed(title, "setAccessibilityValue:")).IsFalse();

            // The tree: the window's children are its elements, each one's parent the element it's in.
            int root = Array.FindIndex(snapshot.Nodes, node => node.Parent < 0);
            nint top = bridge.ElementFor(snapshot.Nodes[root].VisualId);
            nint children = Objc.Send(top, Objc.Sel("accessibilityChildren"));
            await Assert.That((int)Objc.Send(children, Sels.Count)).IsGreaterThan(4);
            await Assert.That(Objc.Send(wifi, Objc.Sel("accessibilityParent"))).IsNotEqualTo(0);

            // A press, a step and a value set reach the app once the bridge is pumped, as the loop does.
            await Assert.That(Objc.SendBool(wifi, Objc.Sel("accessibilityPerformPress"))).IsTrue();
            await Assert.That(Objc.SendBool(volume, Objc.Sel("accessibilityPerformIncrement"))).IsTrue();
            Objc.Call(name, Objc.Sel("setAccessibilityValue:"), Objc.String("Ada"));
            await Assert.That(app.Wifi).IsTrue(); // nothing yet: queued for the app thread
            bridge.Pump();
            host.Settle();
            await Assert.That(app.Wifi).IsFalse();
            await Assert.That(app.Volume.Value).IsEqualTo(36f);
            await Assert.That(app.Name.Text.ToString()).IsEqualTo("Ada");

            // Read again, the elements are the same objects and say what changed.
            bridge.Refresh(force: true, notify: false);
            await Assert.That(bridge.ElementFor(IdOf(bridge, "Wi-Fi", Role.Checkbox))).IsEqualTo(wifi);
            await Assert.That(Number(wifi, "accessibilityValue")).IsEqualTo(0);
            await Assert.That(Text(name, "accessibilityValue")).IsEqualTo("Ada");
            await Assert.That(bridge.ElementCount).IsLessThanOrEqualTo(bridge.Current.Nodes.Length);
        }
        finally
        {
            Objc.PoolPop(pool);
        }
    }

    // The element at a point is the deepest there, as the hit test of the window's view gives it.
    [Test]
    public async Task TheElementAtAPointIsTheDeepestThere()
    {
        if (!OperatingSystem.IsMacOS())
        {
            Skip.Test("NSAccessibility is the Mac's");
            return;
        }

        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(new SettingsApp(),
            new HeadlessOptions { Width = 320, Height = 400, Fonts = fonts, Render = false });
        host.Settle();
        using var bridge = new CocoaAccessibilityBridge(
            (ISemanticTree)host.WindowActions, host.WindowActions, null, static () => { });
        bridge.Attach();
        SemanticNode wifi = Array.Find(bridge.Current.Nodes, node => node.Name == "Wi-Fi")!;
        int root = Array.FindIndex(bridge.Current.Nodes, node => node.Parent < 0);
        nint hit = bridge.HitTest(root, wifi.Bounds.Center.X, wifi.Bounds.Center.Y);
        await Assert.That(hit).IsEqualTo(bridge.ElementFor(wifi.VisualId));
    }

    // The Mac's own client, in another process, reads and drives the Gallery in its window.
    [Test]
    public async Task AVoiceOverClientCanReadAndDriveTheGallery()
    {
        if (!OperatingSystem.IsMacOS())
        {
            Skip.Test("NSAccessibility is the Mac's");
            return;
        }

        string? gallery = WindowsUiaTests.GalleryExe();
        if (gallery == null || !File.Exists(gallery) || !File.Exists("/usr/bin/swift"))
        {
            Skip.Test("the Gallery is not built, or there is no swift");
            return;
        }

        var start = new ProcessStartInfo(gallery, ["--live", "wait 90; quit"])
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(gallery)!,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using Process app = Process.Start(start)!;
        _ = app.StandardOutput.ReadToEndAsync();
        _ = app.StandardError.ReadToEndAsync();
        try
        {
            var psi = new ProcessStartInfo("/usr/bin/swift", [ClientScript, app.Id.ToString(
                System.Globalization.CultureInfo.InvariantCulture)])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            using Process client = Process.Start(psi)!;
            Task<string> output = client.StandardOutput.ReadToEndAsync();
            Task<string> errors = client.StandardError.ReadToEndAsync();
            bool finished = client.WaitForExit(TimeSpan.FromSeconds(180));
            if (!finished)
            {
                client.Kill(true);
            }

            string log = await output + await errors;
            Console.WriteLine(log);
            if (client.ExitCode == 77)
            {
                Skip.Test(log.Trim());
            }

            await Assert.That(finished).IsTrue().Because("the accessibility client timed out");
            await Assert.That(client.ExitCode).IsEqualTo(0).Because(log);
            await Assert.That(log).Contains("OK");
        }
        finally
        {
            if (!app.HasExited)
            {
                app.Kill(true);
            }
        }
    }
}
