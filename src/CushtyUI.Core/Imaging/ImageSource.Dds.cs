using CushtyUI.Imaging.Codecs;

namespace CushtyUI.Imaging;

public sealed partial class ImageSource
{
    // The source may finish loading before a window chooses a renderer, or be shown in two windows
    // with different renderers. Keep only the selected blocks until an atlas actually needs pixels.
    internal sealed class BlockImage(DdsLevel level, byte[] blocks)
    {
        private int _requested;

        public int Width => level.Width;
        public int Height => level.Height;
        public int Format => (int)level.Format;
        public int RowBytes => level.RowBytes;
        public bool StraightAlpha => level.StraightAlpha;
        public byte[] Blocks => blocks;

        public void DecodeInto(Span<byte> pixels) => level.DecodeInto(blocks, pixels);

        private ImageLevel[] DecodeLevels() => DecodeForAtlas(level, blocks);

        public void RequestPixels(ImageSource source)
        {
            if (!ImageCodec.DdsDecoded || Interlocked.Exchange(ref _requested, 1) != 0)
            {
                return;
            }

            Interlocked.Increment(ref s_pending);
            ThreadPool.UnsafeQueueUserWorkItem(static image =>
            {
                try
                {
                    image._levels = image.Compressed!.DecodeLevels();
                }
                catch (Exception error)
                {
                    image.Error = error.Message;
                    image._state = ImageState.Failed;
                }

                NotifyLoaded();
            }, source, preferLocal: false);
        }
    }

    internal BlockImage? Compressed { get; private set; }

    /// <summary>Compressed bytes kept for direct upload and device recovery. Zero for atlas-only images.</summary>
    public int BlockBytes => Compressed?.Blocks.Length ?? 0;

    private static ImageLevel[] DecodeForAtlas(DdsLevel level, ReadOnlySpan<byte> blocks) =>
        BuildLevels(level.Width, level.Height, level.Decode(blocks, keepAlphaMode: true), level.StraightAlpha);

    private ImageLevel[] ReadDds(ReadOnlySpan<byte> data, out int width, out int height)
    {
        DdsLevel level = DdsLevel.Read(data, ImageHeader.MaxPixels, _targetWidth, _targetHeight);
        width = level.ImageWidth;
        height = level.ImageHeight;

        // Large uploads or a missing mip that would need severe minification use the filtered atlas instead.
        const int MaxUploadBytes = 8 * 1024 * 1024;
        const long MaxReduction = 4;
        ReadOnlySpan<byte> blocks = level.Blocks(data);
        if (blocks.Length > MaxUploadBytes ||
            (_targetWidth > 0 && level.Width > MaxReduction * _targetWidth) ||
            (_targetHeight > 0 && level.Height > MaxReduction * _targetHeight))
        {
            return DecodeForAtlas(level, blocks);
        }

        Compressed = new BlockImage(level, blocks.ToArray());
        return [];
    }
}
