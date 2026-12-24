using System.Diagnostics;

namespace CushtyUI.Tests;

// UI Automation, the Windows counterpart of AT-SPI: the Gallery's real window runs in this process and a real UI
// Automation client (Windows PowerShell's UIAutomationClient) walks it, as Narrator or Inspect would.
[NotInParallel("windows")]
public class WindowsUiaTests
{
    // The client, in PowerShell: every page selected through its tab, every control named, patterns driven, focus
    // events heard; "OK" at the end.
    private static readonly string ClientScript = Path.Combine(AppContext.BaseDirectory, "UiaCheck.ps1");

    // The Gallery's executable, built beside the tests (the solution builds it): a process of its own, so that nothing
    // it sets (the Gallery keeps its fonts' ids in statics, and the host sets others) leaks into the tests that run
    // after.
    // The app host the build leaves beside the Gallery's dll: an exe on Windows, a bare name elsewhere.
    private static readonly string GalleryName = OperatingSystem.IsWindows() ? "Gallery.exe" : "Gallery";

    internal static string? GalleryExe()
    {
        string dir = AppContext.BaseDirectory;
        for (int up = 0; up < 10 && dir != null; up++, dir = Path.GetDirectoryName(dir)!)
        {
            string candidate = Path.Combine(dir, "samples", "Gallery", "bin", "Release", "net10.0", GalleryName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    [Test]
    public async Task EveryControlOnEveryPageIsNamedAndDrivableOverUiAutomation()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip.Test("UI Automation is Windows only");
            return;
        }

        string powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!File.Exists(powershell))
        {
            Skip.Test("no Windows PowerShell");
            return;
        }

        if (GalleryExe() is not { } gallery)
        {
            Skip.Test("the Gallery is not built");
            return;
        }

        const string GalleryTitle = "Home"; // the page it opens on, whose Content names the window
        var start = new ProcessStartInfo(gallery)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(gallery)!,
        };
        using Process app = Process.Start(start)!;
        string script = Path.Combine(Path.GetTempPath(), "cushtyui-uia-" + Guid.NewGuid().ToString("N") + ".ps1");
        // A title may have a character past ASCII.
        var withBom = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        File.WriteAllText(script, File.ReadAllText(ClientScript), withBom);
        try
        {
            string arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\" -ProcessId {app.Id}"
                + $" -Title \"{GalleryTitle}\"";
            var psi = new ProcessStartInfo(powershell, arguments)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
            };
            using Process client = Process.Start(psi)!;
            Task<string> output = client.StandardOutput.ReadToEndAsync();
            Task<string> errors = client.StandardError.ReadToEndAsync();
            bool finished = client.WaitForExit(TimeSpan.FromSeconds(240));
            if (!finished)
            {
                client.Kill(true);
            }

            await Assert.That(finished).IsTrue().Because("the UI Automation client timed out");
            string log = await output + await errors;
            Console.WriteLine(log);
            await Assert.That(client.ExitCode).IsEqualTo(0).Because(log);
            await Assert.That(log).Contains("OK");
            bool closed = app.WaitForExit(TimeSpan.FromSeconds(30)); // the client closed its window
            if (!closed)
            {
                app.Kill(true);
            }

            await Assert.That(closed).IsTrue().Because("the app did not close when the client closed its window");
            await Assert.That(app.ExitCode).IsEqualTo(0);
        }
        finally
        {
            if (!app.HasExited)
            {
                app.Kill(true);
            }

            File.Delete(script);
        }
    }
}
