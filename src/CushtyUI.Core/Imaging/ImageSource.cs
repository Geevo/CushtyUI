using System.Numerics;
using CushtyUI.Diagnostics;

namespace CushtyUI.Imaging;

/// <summary>Where an <see cref="ImageSource"/> is in its life.</summary>
public enum ImageState : byte
{
    /// <summary>Being read and decoded on a worker thread; nothing is drawn yet.</summary>
    Loading,
    /// <summary>
    /// Ready to draw. The dimensions are known and the source holds pixels or compressed blocks.
    /// </summary>
    Ready,
    /// <summary>
    /// The file was missing or not an image; <see cref="ImageSource.Error"/> says why. Nothing is drawn.
    /// </summary>
    Failed,
}

/// <summary>
/// Turns encoded image bytes (PNG, JPEG, ...) into straight-alpha RGBA, 8 bits per channel. Called on worker threads.
/// </summary>
public interface IImageDecoder
{
    /// <summary>A short description for logs ("CushtyUI (PNG, JPEG, ...)").</summary>
    string Name { get; }

    /// <summary>
    /// Decodes <paramref name="data"/>. On success <paramref name="rgba"/> holds width × height × 4 bytes, rows
    /// top to bottom, straight (not premultiplied) alpha. On failure <paramref name="error"/> says why.
    /// </summary>
    bool TryDecode(ReadOnlySpan<byte> data, out int width, out int height, out byte[] rgba, out string? error);
}

/// <summary>One level of an image's mip chain: premultiplied RGBA, rows top to bottom.</summary>
internal sealed class ImageLevel(int width, int height, byte[] pixels)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public byte[] Pixels { get; } = pixels;
}

/// <summary>
/// An image for <c>ui.Image(...)</c>. Loading reads and decodes on a worker thread, premultiplies, and builds
/// a mip chain (each level half the size of the one before, box filtered), so the app and render threads never
/// wait on a decode and a large image drawn small is not aliased. Create it once and keep it (a field of the
/// app), not in <c>Render</c>. <see cref="Dispose"/> lets the renderer drop its copy.
/// </summary>
public sealed partial class ImageSource : IDisposable
{
    private static readonly Lock RegistryLock = new();
    private static readonly Dictionary<int, ImageSource> ById = [];
    private static int s_nextId;
    private static int s_pending;
    private static int s_completions;
    private static IImageDecoder s_decoder = BuiltInDecoder.Instance;
    private static bool s_decoderChosen;
    private static List<(ImageSource, Func<byte[]>)>? s_held = [];

    private volatile ImageState _state;
    private ImageLevel[] _levels = [];
    private readonly ManualResetEventSlim _done = new(false);
    private volatile Func<byte[]>? _paint; // set until a painted image is painted
    private int _paintWidth;
    private int _paintHeight;

    private ImageSource(float density, string? path)
    {
        if (!(density > 0))
        {
            throw new ArgumentOutOfRangeException(nameof(density), "Density must be positive.");
        }

        Density = density;
        Path = path;
        lock (RegistryLock)
        {
            Id = ++s_nextId;
            ById[Id] = this;
        }
    }

    /// <summary>
    /// The decoder used for files and bytes: <see cref="BuiltInDecoder"/> (PNG, JPEG, WebP, GIF, BMP, QOI, TGA and
    /// SVG, in C#) unless the app sets another.
    /// </summary>
    public static IImageDecoder Decoder
    {
        get => Volatile.Read(ref s_decoder);
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            lock (RegistryLock)
            {
                s_decoder = value;
                s_decoderChosen = true;
            }

            ReleaseHeld();
        }
    }

    /// <summary>
    /// Hosts call this once the app has had its chance to set <see cref="Decoder"/>: loads started before then (an
    /// image in an app's field initialiser, made before the host exists) are held until now, so they use the
    /// decoder the app chose and not the built-in one.
    /// </summary>
    public static void InstallDefaultDecoder()
    {
        lock (RegistryLock)
        {
            s_decoderChosen = true;
        }

        ReleaseHeld();
    }

    private static void ReleaseHeld()
    {
        List<(ImageSource, Func<byte[]>)>? held;
        lock (RegistryLock)
        {
            (held, s_held) = (s_held, null);
        }

        if (held == null)
        {
            return;
        }

        foreach (var (source, read) in held)
        {
            source.Queue(read);
        }
    }

    /// <summary>
    /// Raised on the worker thread after any image finishes loading: a host wakes for it, to lay the image out and
    /// draw it.
    /// </summary>
    public static event Action? Loaded;

    /// <summary>Loads that have not finished yet, across all images.</summary>
    public static int Pending => Volatile.Read(ref s_pending);

    /// <summary>Goes up by one each time any image finishes loading (ready or failed).</summary>
    public static int Completions => Volatile.Read(ref s_completions);

    /// <summary>Process-wide id, used by the compositor to find the pixels. Never reused.</summary>
    public int Id { get; }

    /// <summary>The file it was loaded from, if any (for messages).</summary>
    public string? Path { get; }

    /// <summary>Loading, ready or failed; an image made by <see cref="Paint"/> is painted by the first read.</summary>
    public ImageState State
    {
        get
        {
            if (_paint != null)
            {
                PaintNow();
            }

            return _state;
        }
    }

    /// <summary>Why loading failed, or null.</summary>
    public string? Error { get; private set; }

    /// <summary>
    /// Image pixels per logical pixel: 2 for an "@2x" asset. The natural size is the pixel size divided by this.
    /// </summary>
    public float Density { get; }

    /// <summary>The picture's width in its own pixels; 0 until <see cref="ImageState.Ready"/>.</summary>
    public int PixelWidth { get; private set; }
    /// <summary>The picture's height in its own pixels; 0 until <see cref="ImageState.Ready"/>.</summary>
    public int PixelHeight { get; private set; }

    /// <summary>
    /// Natural size in logical px (pixel size / <see cref="Density"/>); zero until <see cref="ImageState.Ready"/>.
    /// </summary>
    public Vector2 Size => new(PixelWidth / Density, PixelHeight / Density);

    /// <summary><see cref="Dispose"/> was called: it isn't drawn any more.</summary>
    public bool IsDisposed { get; private set; }

    /// <summary>The mip chain, largest first; empty until <see cref="ImageState.Ready"/>.</summary>
    internal ReadOnlySpan<ImageLevel> Levels => State == ImageState.Ready ? _levels : [];

    /// <summary>Starts loading <paramref name="path"/> in the background.</summary>
    public static ImageSource Load(string path, float density = 1)
    {
        var source = new ImageSource(density, path);
        source.Start(() => File.ReadAllBytes(path));
        return source;
    }

    /// <summary>Starts decoding encoded bytes (a PNG, JPEG, ... file's contents) in the background.</summary>
    public static ImageSource FromEncoded(byte[] data, float density = 1)
    {
        ArgumentNullException.ThrowIfNull(data);
        var source = new ImageSource(density, null);
        source.Start(() => data);
        return source;
    }

    /// <summary>
    /// An image from straight-alpha RGBA pixels (width × height × 4 bytes). The mip chain is built on the calling
    /// thread, so the image is ready on return.
    /// </summary>
    public static ImageSource FromPixels(int width, int height, ReadOnlySpan<byte> rgba, float density = 1)
    {
        if (width <= 0 || height <= 0 || rgba.Length < (long)width * height * 4)
        {
            throw new ArgumentException(
                $"Expected {width}x{height} RGBA pixels ({width * height * 4} bytes), got {rgba.Length}.");
        }

        var source = new ImageSource(density, null);
        source.Finish(BuildLevels(width, height, rgba[..(width * height * 4)].ToArray()), null, notify: false);
        return source;
    }

    /// <summary>
    /// An image painted in code into straight-alpha RGBA pixels (width × height × 4 bytes), painted the first time
    /// something asks whether it is ready: when it is first drawn, on that thread. A view described only to be
    /// searched never paints it.
    /// </summary>
    public static ImageSource Paint(int width, int height, Func<byte[]> paint, float density = 1)
    {
        ArgumentNullException.ThrowIfNull(paint);
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentException($"Expected a positive size, got {width}x{height}.");
        }

        return new ImageSource(density, null) { _paint = paint, _paintWidth = width, _paintHeight = height };
    }

    private void PaintNow()
    {
        lock (_done)
        {
            Func<byte[]>? paint = _paint;
            if (paint == null)
            {
                return;
            }

            byte[] rgba = paint();
            if (rgba.Length < (long)_paintWidth * _paintHeight * 4)
            {
                Finish(null, $"painted {rgba.Length} bytes for {_paintWidth}x{_paintHeight}", notify: false);
            }
            else
            {
                Finish(BuildLevels(_paintWidth, _paintHeight, rgba), null, notify: false);
            }

            _paint = null; // volatile: after the state it publishes
        }
    }

    /// <summary>
    /// Blocks until loading has finished (tests, tools). Returns false on timeout. If no host has chosen a decoder
    /// yet, held loads start now with the current one, rather than waiting for a host that may never come.
    /// </summary>
    public bool Wait(TimeSpan timeout)
    {
        if (!_done.IsSet && State == ImageState.Loading)
        {
            ReleaseHeld();
        }

        return _done.Wait(timeout);
    }

    /// <summary>The image with this id, if it exists and isn't disposed (render thread).</summary>
    public static ImageSource? Find(int id)
    {
        lock (RegistryLock)
        {
            return ById.TryGetValue(id, out ImageSource? source) ? source : null;
        }
    }

    /// <summary>Lets the picture go: elements showing it draw nothing from then on.</summary>
    public void Dispose()
    {
        if (IsDisposed)
        {
            return;
        }

        IsDisposed = true;
        lock (RegistryLock)
        {
            ById.Remove(Id);
        }
    }

    /// <summary>Its number and its size, or how far its loading got.</summary>
    public override string ToString() => _state switch
    {
        ImageState.Ready => $"image #{Id} {PixelWidth}x{PixelHeight}",
        ImageState.Failed => $"image #{Id} failed: {Error}",
        _ => $"image #{Id} loading",
    };

    private void Start(Func<byte[]> read)
    {
        Interlocked.Increment(ref s_pending);
        lock (RegistryLock)
        {
            if (s_held != null && !s_decoderChosen)
            {
                s_held.Add((this, read));
                return;
            }
        }

        Queue(read);
    }

    private void Queue(Func<byte[]> read)
    {
        ThreadPool.UnsafeQueueUserWorkItem(static state =>
        {
            var (self, read) = ((ImageSource, Func<byte[]>))state!;
            ImageLevel[]? levels = null;
            string? error = null;
            try
            {
                byte[] data = read();
                if (Decoder.TryDecode(data, out int width, out int height, out byte[] rgba, out error))
                {
                    levels = BuildLevels(width, height, rgba);
                }
                else
                {
                    error ??= "not an image";
                }
            }
            catch (Exception exception) // reported as Failed: a worker exception would otherwise end the process
            {
                error = exception.Message;
            }

            self.Finish(levels, error, notify: true);
        }, (this, read));
    }

    private void Finish(ImageLevel[]? levels, string? error, bool notify)
    {
        if (levels != null)
        {
            _levels = levels;
            PixelWidth = levels[0].Width;
            PixelHeight = levels[0].Height;
            _state = ImageState.Ready; // volatile: publishes the levels
        }
        else
        {
            Error = Path != null ? $"{Path}: {error}" : error;
            _state = ImageState.Failed;
        }

        _done.Set();
        if (!notify)
        {
            return;
        }

        Interlocked.Increment(ref s_completions);
        Interlocked.Decrement(ref s_pending);
        Loaded?.Invoke();
    }

    /// <summary>
    /// Premultiplies level 0 in place and halves it down to 1×1 with a 2×2 box filter (odd edges average what exists).
    /// </summary>
    internal static ImageLevel[] BuildLevels(int width, int height, byte[] rgba)
    {
        Premultiply(rgba);
        int count = 1 + BitOperations.Log2((uint)Math.Max(width, height));
        var levels = new ImageLevel[count];
        levels[0] = new ImageLevel(width, height, rgba);
        for (int i = 1; i < count; i++)
        {
            ImageLevel src = levels[i - 1];
            int halfWidth = Math.Max(1, (src.Width + 1) / 2), halfHeight = Math.Max(1, (src.Height + 1) / 2);
            levels[i] = new ImageLevel(halfWidth, halfHeight, Halve(src, halfWidth, halfHeight));
        }

        return levels;
    }

    /// <summary>
    /// Writes the picture to a PNG file at its full size, over any there. Returns false without writing a file
    /// when the picture hasn't loaded or <see cref="FromDds"/> supplied compressed blocks.
    /// </summary>
    public bool SavePng(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (ToRgba() is not { } picture)
        {
            return false;
        }

        Png.Save(picture, path);
        return true;
    }

    /// <summary>The full picture with straight alpha, or null for a pending, failed or compressed image.</summary>
    internal RgbaImage? ToRgba()
    {
        if (State != ImageState.Ready || Compressed != null)
        {
            return null;
        }

        ImageLevel full = _levels[0];
        var picture = new RgbaImage(full.Width, full.Height);
        full.Pixels.AsSpan(0, picture.Pixels.Length).CopyTo(picture.Pixels);
        Span<byte> pixels = picture.Pixels;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            int alpha = pixels[i + 3];
            if (alpha is 0 or 255)
            {
                continue;
            }

            for (int channel = i; channel < i + 3; channel++)
            {
                pixels[channel] = (byte)Math.Min(255, ((pixels[channel] * 255) + (alpha / 2)) / alpha);
            }
        }

        return picture;
    }

    private static void Premultiply(byte[] pixels)
    {
        for (int i = 0; i < pixels.Length; i += 4)
        {
            int alpha = pixels[i + 3];
            if (alpha == 255)
            {
                continue;
            }

            pixels[i] = (byte)((pixels[i] * alpha + 127) / 255);
            pixels[i + 1] = (byte)((pixels[i + 1] * alpha + 127) / 255);
            pixels[i + 2] = (byte)((pixels[i + 2] * alpha + 127) / 255);
        }
    }

    private static byte[] Halve(ImageLevel src, int width, int height)
    {
        var dst = new byte[width * height * 4];
        byte[] sourcePixels = src.Pixels;
        int sourceWidth = src.Width, sourceHeight = src.Height;
        for (int y = 0; y < height; y++)
        {
            int y0 = Math.Min(sourceHeight - 1, y * 2), y1 = Math.Min(sourceHeight - 1, y * 2 + 1);
            for (int x = 0; x < width; x++)
            {
                int x0 = Math.Min(sourceWidth - 1, x * 2), x1 = Math.Min(sourceWidth - 1, x * 2 + 1);
                int topLeft = (y0 * sourceWidth + x0) * 4;
                int topRight = (y0 * sourceWidth + x1) * 4;
                int bottomLeft = (y1 * sourceWidth + x0) * 4;
                int bottomRight = (y1 * sourceWidth + x1) * 4;
                int target = (y * width + x) * 4;
                for (int channel = 0; channel < 4; channel++)
                {
                    dst[target + channel] = (byte)((sourcePixels[topLeft + channel] + sourcePixels[topRight + channel]
                        + sourcePixels[bottomLeft + channel] + sourcePixels[bottomRight + channel] + 2) >> 2);
                }
            }
        }

        return dst;
    }
}
