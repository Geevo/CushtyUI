using System.Runtime.CompilerServices;
using CushtyUI.Imaging;

namespace CushtyUI.Tests;

/// <summary>
/// The render thread's image cache lets go of an image once it's disposed, even if nothing draws it again: an app
/// that replaces an animating image with a new one each frame and disposes the old (a browser's animated SVG) kept
/// every frame's pixels for the session, as the cache dropped a disposed image only when its id was resolved again.
/// </summary>
public class ImageCacheTests
{
    [Test]
    public async Task ADisposedImageIsLetGoThoughNothingAsksForItAgain()
    {
        var cache = new ImageCache();
        var gone = new List<WeakReference>();
        for (int frame = 0; frame < 200; frame++)
        {
            gone.Add(DrawOnceAndDispose(cache));
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        int kept = gone.Count(image => image.IsAlive);

        // The last was disposed after the last frame.
        await Assert.That(kept).IsLessThanOrEqualTo(1);
    }

    // A gallery left for a page with no pictures: no new image ever comes, which was what let the old ones go.
    [Test]
    public async Task TheNextFrameLetsGoOfEveryDisposedImage()
    {
        var cache = new ImageCache();
        List<WeakReference> gone = DrawTogetherAndDispose(cache, 10);

        cache.BeginPass();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        await Assert.That(gone.Count(image => image.IsAlive)).IsEqualTo(0);
    }

    [Test]
    public async Task ThePageShrinksOnceItsImagesAreDisposed()
    {
        var cache = new ImageCache();
        ImageSource[] images = DrawTogether(cache, 40);
        int full = cache.Page.Size;
        await Assert.That(full).IsGreaterThanOrEqualTo(512);

        // All still the app's, on screen or not: a rest leaves the page as it is.
        await Assert.That(cache.Trim()).IsFalse();
        await Assert.That(cache.Page.Size).IsEqualTo(full);

        foreach (ImageSource image in images.Skip(1))
        {
            image.Dispose();
        }

        await Assert.That(cache.Trim()).IsTrue();
        await Assert.That(cache.Page.Size).IsEqualTo(256);
        await Assert.That(cache.Trim()).IsFalse(); // small already

        // The one left is copied in again as it's drawn.
        cache.BeginPass();
        ImageEntry entry = cache.Get(cache.Resolve(images[0].Id)!, 0);
        await Assert.That(entry.Width).IsEqualTo(Side);
        await Assert.That(cache.Page.UsedHeight).IsGreaterThan(0);
        images[0].Dispose();
    }

    [Test]
    public async Task AnImageStillShownIsResolvedAfterASweep()
    {
        var cache = new ImageCache();
        ImageSource shown = ImageSource.FromPixels(2, 2, new byte[16]);
        await Assert.That(cache.Resolve(shown.Id)).IsSameReferenceAs(shown);
        for (int frame = 0; frame < 200; frame++)
        {
            DrawOnceAndDispose(cache);
        }

        await Assert.That(cache.Resolve(shown.Id)).IsSameReferenceAs(shown);
        shown.Dispose();
        await Assert.That(cache.Resolve(shown.Id)).IsNull();
    }

    private const int Side = 128;

    private static ImageSource[] DrawTogether(ImageCache cache, int count)
    {
        cache.BeginPass();
        var images = new ImageSource[count];
        for (int i = 0; i < count; i++)
        {
            images[i] = ImageSource.FromPixels(Side, Side, new byte[Side * Side * 4]);
            cache.Get(cache.Resolve(images[i].Id)!, 0);
        }

        return images;
    }

    // Apart, so the test holds no image on its own stack.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<WeakReference> DrawTogetherAndDispose(ImageCache cache, int count)
    {
        ImageSource[] images = DrawTogether(cache, count);
        foreach (ImageSource image in images)
        {
            image.Dispose();
        }

        return [.. images.Select(image => new WeakReference(image))];
    }

    // Draws a new image once, as one frame would, and disposes it, as the next frame's replacement would.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference DrawOnceAndDispose(ImageCache cache)
    {
        ImageSource image = ImageSource.FromPixels(64, 64, new byte[64 * 64 * 4]);
        cache.BeginPass();
        cache.Get(cache.Resolve(image.Id)!, 0);
        image.Dispose();
        return new WeakReference(image);
    }
}
