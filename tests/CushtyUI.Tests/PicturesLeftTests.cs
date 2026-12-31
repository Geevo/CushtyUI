using System.Runtime.CompilerServices;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Imaging;

namespace CushtyUI.Tests;

/// <summary>
/// A page of pictures is left and its pictures disposed: once the window rests, their pixels and the page they were
/// drawn from are given back, though no other picture is ever shown.
/// </summary>
public class PicturesLeftTests
{
    // Alone: what another test's window collects as it rests counts for the whole process.
    [Test]
    [NotInParallel]
    public async Task ALeftGallerysPicturesAreGivenBackAtRest()
    {
        var page = new GalleryPage();
        using var host = new HeadlessHost(page, new HeadlessOptions { Width = 800, Height = 600 });
        host.Settle();
        page.ShowOthers(); // the first ten are out of sight when the page is left
        host.Settle();
        List<WeakReference> pictures = page.Pictures;
        RgbaImage gallery = host.Capture();
        int size = host.Compositor.Images.Page.Size;
        await Assert.That(size).IsGreaterThanOrEqualTo(512);

        // The app's own still, so a rest keeps them. It collects too: from here on hardly anything is allocated.
        host.Advance(UiContext.RestSeconds + 1);
        await Assert.That(host.Compositor.Images.Page.Size).IsEqualTo(size);

        Leave(page);
        host.PointerMove(20, 20);
        host.Settle();
        host.Advance(UiContext.RestSeconds + 1);
        host.Settle();

        await Assert.That(pictures.Count(picture => picture.IsAlive)).IsEqualTo(0);
        await Assert.That(host.Compositor.Images.Page.Size).IsEqualTo(256);

        // The logo stayed, and is drawn from its new place.
        RgbaImage left = host.Capture();
        const int InTheLogo = 64;
        bool same = left.Pixel(InTheLogo, InTheLogo).SequenceEqual(gallery.Pixel(InTheLogo, InTheLogo));
        await Assert.That(same).IsTrue();
        page.Logo.Dispose();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Leave(GalleryPage page) => page.Leave();
}

/// <summary>A logo with ten pictures beside it, then ten others, then none.</summary>
internal sealed class GalleryPage : App
{
    private const int Side = 128;
    private const int AtOnce = 10;

    private int _first;
    private ImageSource[] _pictures = [.. Enumerable.Range(0, 20).Select(Paint)];

    public ImageSource Logo { get; } = Paint(20);

    public List<WeakReference> Pictures => [.. _pictures.Select(picture => new WeakReference(picture))];

    public void ShowOthers()
    {
        _first = AtOnce;
        Invalidate();
    }

    public void Leave()
    {
        foreach (ImageSource picture in _pictures)
        {
            picture.Dispose();
        }

        _pictures = [];
        Invalidate();
    }

    protected override void Render()
    {
        using (Row().Wrap())
        {
            Image(Logo, id: "logo", label: "Logo").Size(Side, Side);
            for (int i = _first; i < Math.Min(_first + AtOnce, _pictures.Length); i++)
            {
                Image(_pictures[i], id: i, label: "Picture").Size(Side, Side);
            }
        }
    }

    // One colour each, and none the same.
    private static ImageSource Paint(int picture)
    {
        byte[] pixels = new byte[Side * Side * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = (byte)(picture * 12);
            pixels[i + 1] = 120;
            pixels[i + 2] = (byte)(255 - (picture * 12));
            pixels[i + 3] = 255;
        }

        return ImageSource.FromPixels(Side, Side, pixels);
    }
}
