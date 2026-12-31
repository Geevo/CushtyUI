using System.Numerics;
using System.Runtime.Intrinsics;
using CushtyUI.Diagnostics;
using CushtyUI.Imaging.Codecs;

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
/// An image for <c>ui.Image(...)</c>. A worker reads the image and builds a chain of smaller, filtered
/// versions for drawing at different sizes. A DDS can supply a compressed level for direct upload instead.
/// Create the source once and keep it in a field. <see cref="Dispose"/> lets the renderer drop its copy.
/// </summary>
public sealed partial class ImageSource : IDisposable
{
    private static readonly Lock RegistryLock = new();
    private static readonly Dictionary<int, ImageSource> ById = [];
    private static int s_nextId;
    private static int s_pending;
    private static int s_completions;
    private static IImageDecoder? s_decoder; // null for the built-in one, which an app loading no image leaves out
    private static bool s_decoderChosen;
    private static List<Action>? s_held = []; // starts each load: nothing here names the loading, so it can trim

    private volatile ImageState _state;
    private volatile ImageLevel[] _levels = [];
    private readonly int _targetWidth;
    private readonly int _targetHeight;
    private readonly ManualResetEventSlim _done = new(false);
    private volatile Func<byte[]>? _paint; // set until a painted image is painted

    private ImageSource(float density, string? path, int width = 0, int height = 0)
    {
        if (!(density > 0))
        {
            throw new ArgumentOutOfRangeException(nameof(density), "Density must be positive.");
        }

        Density = density;
        Path = path;
        _targetWidth = width;
        _targetHeight = height;
        lock (RegistryLock)
        {
            Id = ++s_nextId;
            ById[Id] = this;
        }
    }

    /// <summary>
    /// The decoder used for files and bytes: <see cref="BuiltInDecoder"/> (PNG, JPEG, WebP, GIF, BMP, QOI, TGA,
    /// DDS and SVG, in C#) unless the app sets another.
    /// </summary>
    public static IImageDecoder Decoder
    {
        get => Volatile.Read(ref s_decoder) ?? BuiltInDecoder.Instance;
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

    /// <summary>The app's own decoder's name; null for the built-in one, which asking doesn't bring in.</summary>
    internal static string? AppDecoderName => Volatile.Read(ref s_decoder)?.Name;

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
        List<Action>? held;
        lock (RegistryLock)
        {
            (held, s_held) = (s_held, null);
        }

        if (held == null)
        {
            return;
        }

        foreach (Action start in held)
        {
            start();
        }
    }

    /// <summary>
    /// Raised on the worker thread when a load finishes so hosts can lay out and draw the image.
    /// A DDS can raise it again when a renderer requests pixels for its atlas.
    /// </summary>
    public static event Action? Loaded;

    /// <summary>Loads and atlas decodes still running, across all images.</summary>
    public static int Pending => Volatile.Read(ref s_pending);

    /// <summary>Goes up once per completed load or atlas decode, including failures.</summary>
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

    /// <summary>The mip chain for the atlas, largest first. Empty until decoded.</summary>
    internal ReadOnlySpan<ImageLevel> Levels => State == ImageState.Ready ? _levels : [];

    /// <summary>Whether an atlas can draw this image. A DDS can be ready for direct upload first.</summary>
    internal bool HasPixels => _levels.Length != 0;

    /// <summary>Starts loading <paramref name="path"/> in the background.</summary>
    public static ImageSource Load(string path, float density = 1)
    {
        var source = new ImageSource(density, path);
        source.Start(() => File.ReadAllBytes(path));
        return source;
    }

    /// <summary>
    /// Loads a file in the background. For a BC1, BC3 or BC7 DDS, keep the smallest mip covering
    /// <paramref name="width"/> by <paramref name="height"/> physical pixels. Other formats ignore the hint.
    /// <see cref="Size"/> always uses the original dimensions divided by <paramref name="density"/>.
    /// </summary>
    public static ImageSource Load(string path, int width, int height, float density = 1)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var source = new ImageSource(density, path, width, height);
        source.Start(() => File.ReadAllBytes(path));
        return source;
    }

    /// <summary>
    /// Decodes a file's contents in the background. Keep the bytes unchanged until loading finishes.
    /// </summary>
    public static ImageSource FromEncoded(byte[] data, float density = 1)
    {
        ArgumentNullException.ThrowIfNull(data);
        var source = new ImageSource(density, null);
        source.Start(() => data);
        return source;
    }

    /// <summary>
    /// Decodes bytes in the background. For a BC1, BC3 or BC7 DDS, keep the smallest mip covering
    /// <paramref name="width"/> by <paramref name="height"/> physical pixels. Other formats ignore the hint.
    /// <see cref="Size"/> always uses the original dimensions divided by <paramref name="density"/>.
    /// Keep the bytes unchanged until loading finishes.
    /// </summary>
    public static ImageSource FromEncoded(byte[] data, int width, int height, float density = 1)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var source = new ImageSource(density, null, width, height);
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
        ImageLevel[] levels = BuildLevels(width, height, rgba[..(width * height * 4)].ToArray());
        source.Finish(levels, null, notify: false, width, height);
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

        return new ImageSource(density, null, width, height) { _paint = paint };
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
            if (rgba.Length < (long)_targetWidth * _targetHeight * 4)
            {
                string error = $"painted {rgba.Length} bytes for {_targetWidth}x{_targetHeight}";
                Finish(null, error, notify: false, 0, 0);
            }
            else
            {
                ImageLevel[] levels = BuildLevels(_targetWidth, _targetHeight, rgba);
                Finish(levels, null, notify: false, _targetWidth, _targetHeight);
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

        Interlocked.Increment(ref s_disposals); // last: who sees the new count finds the image gone
    }

    /// <summary>Images disposed so far, by which a render thread knows there are some to let go.</summary>
    internal static int Disposals => Volatile.Read(ref s_disposals);

    private static int s_disposals;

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
                s_held.Add(() => Queue(read));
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
            int width = 0, height = 0;
            string? error = null;
            try
            {
                byte[] data = read();
                IImageDecoder decoder = Decoder;
                if (decoder is BuiltInDecoder && data.AsSpan().StartsWith("DDS "u8) && ImageCodec.DdsDecoded)
                {
                    levels = self.ReadDds(data, out width, out height);
                }
                else if (decoder.TryDecode(data, out width, out height, out byte[] rgba, out error))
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

            self.Finish(levels, error, notify: true, width, height);
        }, (this, read));
    }

    private void Finish(ImageLevel[]? levels, string? error, bool notify, int width, int height)
    {
        if (levels != null)
        {
            _levels = levels;
            PixelWidth = width;
            PixelHeight = height;
            _state = ImageState.Ready; // volatile: publishes the levels
        }
        else
        {
            Error = Path != null ? $"{Path}: {error}" : error;
            _state = ImageState.Failed;
        }

        _done.Set();
        if (notify)
        {
            NotifyLoaded();
        }
    }

    private static void NotifyLoaded()
    {
        Interlocked.Increment(ref s_completions);
        Interlocked.Decrement(ref s_pending);
        Loaded?.Invoke();
    }

    /// <summary>
    /// Premultiplies straight alpha in place and halves the image with a 2×2 box filter.
    /// </summary>
    internal static ImageLevel[] BuildLevels(int width, int height, byte[] rgba, bool straightAlpha = true)
    {
        if (straightAlpha)
        {
            Premultiply(rgba.AsSpan(0, width * height * 4));
        }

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
    /// Writes the picture to a PNG file, replacing any there. A DDS is saved at its selected mip's resolution.
    /// Returns false without writing a file when the picture hasn't loaded.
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

    /// <summary>The retained picture with straight alpha, or null for a pending or failed image.</summary>
    internal RgbaImage? ToRgba()
    {
        if (State != ImageState.Ready)
        {
            return null;
        }

        if (Compressed is { } block && ImageCodec.DdsDecoded)
        {
            var decoded = new RgbaImage(block.Width, block.Height);
            block.DecodeInto(decoded.Pixels);
            return decoded;
        }

        ImageLevel full = _levels[0];
        var picture = new RgbaImage(full.Width, full.Height);
        full.Pixels.AsSpan(0, picture.Pixels.Length).CopyTo(picture.Pixels);
        DecodedImage.Unpremultiply(picture.Pixels);
        return picture;
    }

    private static void Premultiply(Span<byte> pixels)
    {
        int offset = 0;
        if (Vector.IsHardwareAccelerated && BitConverter.IsLittleEndian)
        {
            var mask = new Vector<uint>(0xff000000u);
            for (; offset <= pixels.Length - Vector<byte>.Count; offset += Vector<byte>.Count)
            {
                var colours = new Vector<uint>(pixels[offset..]);
                if ((colours & mask) == mask)
                {
                    continue;
                }

                // Each pixel is two 16-bit lanes, RG and BA. Give each lane the same alpha factor.
                Vector<uint> alpha = colours >> 24;
                var factors = Vector.AsVectorUInt16(alpha | (alpha << 16));
                // Scale the low and high bytes separately. 255 scaled by alpha restores the original alpha.
                var redBlue = Scale(Vector.AsVectorUInt16(colours) & new Vector<ushort>(255), factors);
                var greenAlpha = Scale(Vector.AsVectorUInt16(colours | mask) >> 8, factors);
                Vector.AsVectorByte(redBlue | (greenAlpha << 8)).CopyTo(pixels[offset..]);
            }
        }

        for (int i = offset; i < pixels.Length; i += 4)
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

    private static Vector<ushort> Scale(Vector<ushort> colours, Vector<ushort> factors)
    {
        // Exact rounded division by 255 for products through 255 * 255; the biased sum still fits in 16 bits.
        Vector<ushort> biased = (colours * factors) + new Vector<ushort>(128);
        return (biased + (biased >> 8)) >> 8;
    }

    private static byte[] Halve(ImageLevel src, int width, int height)
    {
        var dst = new byte[width * height * 4];
        if (src.Width == 1)
        {
            // One column has the same pairs in memory as one row.
            ReadOnlySpan<byte> column = src.Pixels.AsSpan(0, src.Height * 4);
            HalveRow(column, column, dst);
            return dst;
        }

        int stride = src.Width * 4;
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<byte> top = src.Pixels.AsSpan(y * 2 * stride, stride);
            ReadOnlySpan<byte> bottom = src.Pixels.AsSpan(Math.Min(src.Height - 1, (y * 2) + 1) * stride, stride);
            HalveRow(top, bottom, dst.AsSpan(y * width * 4, width * 4));
        }

        return dst;
    }

    // The film camera also halves a pair of rows, but always produces an opaque frame.
    internal static void HalveRow(ReadOnlySpan<byte> top, ReadOnlySpan<byte> bottom, Span<byte> target,
        bool opaque = false)
    {
        int offset = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            uint alpha = BitConverter.IsLittleEndian ? 0xff000000u : 0x000000ffu;
            var mask = Vector128.Create(opaque ? alpha : 0u).AsByte();
            // Eight pixels from each row make four output pixels.
            for (; offset <= top.Length - 32; offset += 32)
            {
                var low = Average(top[offset..], bottom[offset..]);
                var high = Average(top[(offset + 16)..], bottom[(offset + 16)..]);
                (Vector128.Narrow(low, high) | mask).CopyTo(target[(offset / 2)..]);
            }
        }

        for (; offset < top.Length; offset += 8)
        {
            int right = Math.Min(offset + 4, top.Length - 4);
            for (int channel = 0; channel < 4; channel++)
            {
                int sum = top[offset + channel] + top[right + channel]
                    + bottom[offset + channel] + bottom[right + channel];
                target[(offset / 2) + channel] = (byte)((sum + 2) >> 2);
            }

            if (opaque)
            {
                target[(offset / 2) + 3] = 255;
            }
        }
    }

    private static Vector128<ushort> Average(ReadOnlySpan<byte> top, ReadOnlySpan<byte> bottom)
    {
        // Round once, after both rows have been added.
        Vector128<ushort> sum = PairSums(Vector128.Create(top)) + PairSums(Vector128.Create(bottom));
        return (sum + Vector128.Create((ushort)2)) >> 2;
    }

    private static Vector128<ushort> PairSums(Vector128<byte> pixels)
    {
        // Put the even pixels in the low half and the odd pixels in the high half.
        Vector128<byte> pairs = Vector128.Shuffle(pixels.AsUInt32(), Vector128.Create(0u, 2, 1, 3)).AsByte();
        return Vector128.WidenLower(pairs) + Vector128.WidenUpper(pairs);
    }
}
