using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Diagnostics;
using CushtyUI.Rendering;
using CushtyUI.Text;

namespace CushtyUI.Hosting;

/// <summary>
/// Answers <c>PictureOf</c>: the frame just drawn is drawn again off screen, as a window's own surface can't be read
/// back, and each element asked for is cut out of it.
/// </summary>
internal static class ElementPictures
{
    /// <summary>
    /// Takes the pictures asked for since the last frame. Call it after the frame's own draw: a renderer takes what
    /// changed in the atlases as it draws, and the window's must have had it first.
    /// </summary>
    public static void Take(
        PictureRequests requests,
        Compositor compositor,
        Scene.Scene scene,
        GlyphCache? glyphs,
        RendererBackend backend,
        double time)
    {
        List<int> asked = compositor.PicturesAsked;
        int answered = 0;
        try
        {
            RgbaImage? frame = null;
            for (; answered < asked.Count; answered++)
            {
                if (compositor.ShownPixels(asked[answered], time) is not { } part)
                {
                    requests.Answer(null);
                    continue;
                }

                frame ??= DrawAgain(compositor, scene, glyphs, backend);
                RgbaImage picture = Cut(frame, part.X, part.Y, part.Width, part.Height);
                requests.Answer(new ElementPicture(picture, compositor.Scale));
            }
        }
#pragma warning disable CA1031 // the command that asked hears it; the window goes on drawing
        catch (Exception error)
        {
            for (; answered < asked.Count; answered++)
            {
                requests.Fail(error);
            }
        }
#pragma warning restore CA1031
        asked.Clear();
    }

    private static RgbaImage DrawAgain(
        Compositor compositor, Scene.Scene scene, GlyphCache? glyphs, RendererBackend backend)
    {
        int width = compositor.ViewportPixelWidth;
        int height = compositor.ViewportPixelHeight;
        using IRenderer renderer = RendererFactory.CreateOffscreen(backend, width, height);
        renderer.Origin = compositor.Inset;
        FrameStatus status = renderer.BeginFrame();
        if (status != FrameStatus.Presented)
        {
            throw new InvalidOperationException($"The picture couldn't be drawn: {status}.");
        }

        renderer.EndFrame(scene, compositor.ClearColor, compositor.Scale, glyphs, compositor.Images);
        var frame = new RgbaImage(width, height);
        renderer.ReadPixels(frame.Pixels);
        if (compositor.Blurred)
        {
            FillBehind(frame.Pixels, compositor.Background);
        }

        return frame;
    }

    // A picture has no desktop behind it: where the window shows that, it has the window's own background, as it does
    // on a system that can't blur.
    private static void FillBehind(Span<byte> pixels, ColorF background)
    {
        Vector4 behind = background.ToVector4() * 255;
        for (int at = 0; at < pixels.Length; at += 4)
        {
            float left = 1 - (pixels[at + 3] / 255f);
            if (left > 0)
            {
                pixels[at] = (byte)MathF.Min(255, MathF.Round(pixels[at] + (behind.X * left)));
                pixels[at + 1] = (byte)MathF.Min(255, MathF.Round(pixels[at + 1] + (behind.Y * left)));
                pixels[at + 2] = (byte)MathF.Min(255, MathF.Round(pixels[at + 2] + (behind.Z * left)));
                pixels[at + 3] = 255;
            }
        }
    }

    private static RgbaImage Cut(RgbaImage frame, int left, int top, int width, int height)
    {
        var part = new RgbaImage(width, height);
        int rowBytes = width * 4;
        for (int row = 0; row < height; row++)
        {
            int from = (((top + row) * frame.Width) + left) * 4;
            frame.Pixels.AsSpan(from, rowBytes).CopyTo(part.Pixels.AsSpan(row * rowBytes));
        }

        return part;
    }
}
