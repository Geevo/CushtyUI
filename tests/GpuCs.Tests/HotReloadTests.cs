using System.Reflection;
using System.Reflection.Metadata;
using GpuCs.Desktop;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// When hot reload patches a page's code, the window renders again with it, keeping the page's state: the runtime
// finds the handler by the assembly's MetadataUpdateHandler attribute and calls it on its own thread.
[NotInParallel(nameof(HotReloadTests))] // PatchedApp.Heading is one for both tests
public class HotReloadTests
{
    private sealed class PatchedApp : UiApp<SubMsg>
    {
        // Stands in for the code a patch replaces: what Render says before and after.
        public static string Heading { get; set; } = "Before";

        protected override void Render(Ui<SubMsg> ui)
        {
            ui.Text(Heading);
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
        }
    }

    [Test]
    public async Task APatchRendersEveryWindowAgainFromAnotherThread()
    {
        if (Allocations.Measured) // NativeAOT
        {
            Skip.Test("NativeAOT is never patched, and its build leaves the handler out");
        }

        using FontLibrary fonts = Headless.BundledFonts();
        var options = new HeadlessOptions { Width = 200, Height = 100, Fonts = fonts };
        PatchedApp.Heading = "Before";
        var app = new PatchedApp();
        using var host = new HeadlessHost(app, options);
        // A test process is never patched, so its apps don't add themselves (HotReload.On): this one is added.
        HotReload.Add(app);
        HotReload.OnlyFor.Value = app;
        host.Settle();
        await Assert.That(host.Find("Before", Role.Text)).IsNotNull();

        MetadataUpdateHandlerAttribute[] handlers =
            [.. typeof(HeadlessHost).Assembly.GetCustomAttributes<MetadataUpdateHandlerAttribute>()];
        await Assert.That(handlers.Length).IsEqualTo(1);

        PatchedApp.Heading = "After";
        MethodInfo update =
            handlers[0].HandlerType.GetMethod("UpdateApplication", BindingFlags.Public | BindingFlags.Static)!;
        await Task.Run(() => update.Invoke(null, [null]));
        host.Settle();

        await Assert.That(host.Find("After", Role.Text)).IsNotNull();
    }

    [Test]
    public async Task AScriptWaitingForItsNextLineReadsThePatchedPage()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var options = new HeadlessOptions { Width = 200, Height = 100, Fonts = fonts };
        PatchedApp.Heading = "Before";
        var app = new PatchedApp();
        using var host = new HeadlessHost(app, options);
        // A test process is never patched, so its apps don't add themselves (HotReload.On): this one is added.
        HotReload.Add(app);
        HotReload.OnlyFor.Value = app;
        host.Settle();

        // dotnet watch patches the code from its own thread while the script waits on its second line.
        var input = new PatchingReader("find \"Before\"", "find \"After\"");
        var output = new StringWriter();
        int code = HeadlessScript.Execute(host, input, output, interactive: false);

        await Assert.That(output.ToString()).Contains("note: the code was patched");
        await Assert.That(code).IsEqualTo(0);
    }

    // Gives its lines one at a time, and before the second patches what the page says from another thread.
    private sealed class PatchingReader(params string[] lines) : TextReader
    {
        private int _line;

        public override string? ReadLine()
        {
            if (_line == 1)
            {
                PatchedApp.Heading = "After";
                Task.Run(() => HotReload.UpdateApplication(null)).Wait();
            }

            return _line < lines.Length ? lines[_line++] : null;
        }
    }
}
