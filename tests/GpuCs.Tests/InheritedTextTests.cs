using GpuCs.Diagnostics;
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

    // A picker's text is its label, as a button's or a checkbox's is: a colour set on the control is the text's.
    [Test]
    public async Task APickersTextColourReachesTheTextItShows()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var select = new SelectState();
        var date = new DateState(new DateOnly(2026, 11, 10));
        var colour = new ColorState(ColorF.White);
        SelectOption[] options = [new("GET")];
        var red = new ColorF(1, 0, 0, 1);
        using var host = new HeadlessHost(
            new SceneApp(
                ui =>
                {
                    ui.Select(select, options, default).Label("Method").TextColor(red);
                    ui.DateField(date, default).Label("Day").TextColor(red);
                    ui.ColorField(colour, default).Label("Ink").TextColor(red);
                },
                _ => { }),
            new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts });
        host.Settle();
        foreach (string picker in (string[])["Method", "Day", "Ink"])
        {
            await Assert.That(HasRed(host.Capture(), host.Find(picker, Role.ComboBox).Bounds)).IsTrue().Because(picker);
        }
    }

    private static bool HasRed(RgbaImage picture, RectF bounds)
    {
        for (int y = (int)bounds.Y; y < bounds.Bottom; y++)
        {
            for (int x = (int)bounds.X; x < bounds.Right; x++)
            {
                Span<byte> pixel = picture.Pixel(x, y);
                if (pixel[0] > 150 && pixel[1] < 80 && pixel[2] < 80)
                {
                    return true;
                }
            }
        }

        return false;
    }
}
