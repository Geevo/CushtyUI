using GpuCs.Hosting;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

internal sealed class InheritedFontApp : App
{
    private const string Letters = "iiiiiiii";

    protected override void Render()
    {
        Root.Pad(12).Gap(4).ItemsStart();
        Text(Letters).Label("Plain");
        Text(Letters).Font(FontId.Monospace).Label("Own");
        using (Column().Font(FontId.Monospace).ItemsStart())
        {
            Text(Letters).Label("Column's");
            using (Row())
            {
                Text(Letters).Label("Two up");
                Text(Letters).Font(FontId.Regular).Label("Back");
            }
        }
    }
}

/// <summary>A font set on a container is what the text in it is written in, until one inside says otherwise.</summary>
public class InheritedTextTests
{
    [Test]
    public async Task AContainersFontReachesTheTextInIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new InheritedFontApp(),
            new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        float plain = host.Find("Plain").Bounds.Width;
        float own = host.Find("Own").Bounds.Width;
        await Assert.That(own).IsGreaterThan(plain + 5);
        await Assert.That(host.Find("Column's").Bounds.Width).IsEqualTo(own);
        await Assert.That(host.Find("Two up").Bounds.Width).IsEqualTo(own);
        await Assert.That(host.Find("Back").Bounds.Width).IsEqualTo(plain);
    }
}
