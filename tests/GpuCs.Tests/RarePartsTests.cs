using GpuCs.Hosting;
using GpuCs.Motion;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>What few elements have is kept beside them, for those that have it and only while they do.</summary>
public class RarePartsTests
{
    private sealed class PartsApp : App
    {
        public bool Plain = true;

        protected override void Render()
        {
            using (Column(id: "page").Gap(8).Pad(8))
            {
                for (int row = 0; row < 20; row++)
                {
                    if (Plain)
                    {
                        Box(id: row).Size(40, 10).Fill(Colors.Accent);
                    }
                    else
                    {
                        Box(id: 100 + row).Size(40, 10).Fill(Colors.Accent).Shadow(Colors.PopupShadow).Rotate(0.2f);
                    }
                }
            }
        }
    }

    [Test]
    public async Task ARemovedElementsPartsGoWithItAndItsPlaceIsTakenPlain()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PartsApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 200, Height = 400, Fonts = fonts });
        host.Settle();
        byte[] plain = [.. host.Capture().Pixels];
        int before = app.Tree.RareParts;

        app.Plain = false;
        app.Invalidate();
        host.Settle();
        await Assert.That(app.Tree.RareParts).IsGreaterThanOrEqualTo(before + 40);
        await Assert.That(host.Capture().Pixels.AsSpan().SequenceEqual(plain)).IsFalse();

        app.Plain = true;
        app.Invalidate();
        host.Settle();
        await Assert.That(app.Tree.RareParts).IsEqualTo(before);
        await Assert.That(host.Capture().Pixels.AsSpan().SequenceEqual(plain)).IsTrue();
    }
}
