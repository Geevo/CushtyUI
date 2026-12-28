using CushtyUI.Imaging.Codecs;

namespace CushtyUI.Imaging;

public sealed partial class ImageSource
{
    /// <summary>
    /// One compressed mip, which can load before a window chooses its renderer. Windows using an atlas
    /// share a single background decode of the same blocks.
    /// </summary>
    internal sealed class BlockImage(DdsLevel level, byte[] blocks)
    {
        private int _requested;

        /// <summary>Width of the selected mip in texels, excluding any padding in the last block.</summary>
        public int Width => level.Width;

        /// <summary>Height of the selected mip in texels, excluding any padding in the last block.</summary>
        public int Height => level.Height;

        /// <summary>DXGI format number for the shader resource, with RGB treated as display bytes.</summary>
        public int Format => (int)level.Format;

        /// <summary>Byte pitch of a row of 4×4 blocks, including the padded edge.</summary>
        public int RowBytes => level.RowBytes;

        /// <summary>Whether to multiply each texel by its alpha before filtering.</summary>
        public bool StraightAlpha => level.StraightAlpha;

        /// <summary>Owned copy of the selected mip for first upload and device recovery.</summary>
        public byte[] Blocks => blocks;

        /// <summary>Whether a window has shown the blocks themselves, so taking them away would leave a gap.</summary>
        public bool Drawn { get; set; }

        public void DecodeInto(Span<byte> pixels) => level.DecodeInto(blocks, pixels);

        private ImageLevel[] DecodeLevels() => DecodeForAtlas(level, blocks);

        // Multiple windows can reach the same source on different render threads before the worker finishes.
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

    /// <summary>The mip available for direct upload, retained even if another window needs the atlas.</summary>
    internal BlockImage? Compressed { get; private set; }

    /// <summary>Compressed bytes kept for direct upload and device recovery. Zero for atlas-only images.</summary>
    public int BlockBytes => Compressed?.Blocks.Length ?? 0;

    private static ImageLevel[] DecodeForAtlas(DdsLevel level, ReadOnlySpan<byte> blocks)
    {
        byte[] pixels = level.Decode(blocks, keepAlphaMode: true);
        return BuildLevels(level.Width, level.Height, pixels, level.StraightAlpha);
    }

    private ImageLevel[] ReadDds(ReadOnlySpan<byte> data, out int width, out int height)
    {
        var level = DdsLevel.Read(data, ImageHeader.MaxPixels, _targetWidth, _targetHeight);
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
