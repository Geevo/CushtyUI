using System.Runtime.CompilerServices;
using GpuCs.Desktop;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// A using round a Box, which doesn't open: A chat app port wrote one, its children went in the row it was in, and
/// the error named the row. GPUCS008 finds it as it's typed; at run time the error names the Box.
/// </summary>
internal sealed class UsingBoxApp : UiApp
{
    public int BoxLine;
    public string? Refused;

    protected override void Render(Ui<Command> ui)
    {
        using (ui.Row(key: 1, gap: 8))
        {
            try
            {
                BoxLine = NextLine();
#pragma warning disable GPUCS008 // the mistake under test
                using (ui.Box(key: 2, padding: 8))
#pragma warning restore GPUCS008
                {
                    ui.Text("In the row, not the box", key: 3);
                }
            }
            catch (InvalidOperationException error)
            {
                Refused = error.Message;
            }
        }
    }

    // The line two below the call: the using after the pragma.
    private static int NextLine([CallerLineNumber] int line = 0) => line + 2;
}

public class UsingBoxTests
{
    [Test]
    public async Task AUsingRoundABoxNamesTheBoxNotItsParent()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new UsingBoxApp();
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        await Assert.That(app.Refused).Contains($"UsingBoxTests.cs:{app.BoxLine} is in a using but doesn't open");
    }
}
