using CushtyUI.Imaging;
using CushtyUI.Scene;

namespace CushtyUI.Graphics.D3D11;

internal sealed unsafe partial class D3D11Renderer
{
    private readonly record struct DdsTexture(ImageSource Source, Texture Texture);

    private readonly Dictionary<int, DdsTexture> _dds = [];

    private void ReleaseDds(bool all)
    {
        foreach ((int id, DdsTexture image) in _dds)
        {
            if (all || image.Source.IsDisposed)
            {
                image.Texture.Release();
                _dds.Remove(id);
            }
        }
    }

    private nint DdsView(int id)
    {
        if (_dds.TryGetValue(id, out DdsTexture image))
        {
            return image.Texture.Read;
        }

        if (ImageSource.Find(id) is not { Compressed: { } level } source)
        {
            return 0;
        }

        // The texture covers whole 4 by 4 blocks. The quad only shows the original dimensions.
        uint width = (uint)(source.PixelWidth + 3) & ~3u;
        uint height = (uint)(source.PixelHeight + 3) & ~3u;
        Texture? texture = null;
        try
        {
            MakeTexture(ref texture, width, height, 1, (int)level.Format, target: false);
            var box = new Native.Box { Right = width, Bottom = height, Back = 1 };
            fixed (byte* data = level.Blocks)
            {
                Upload(texture!.Resource, box, data, (uint)level.RowBytes);
            }

            _dds.Add(id, new DdsTexture(source, texture));
            return texture.Read;
        }
        catch
        {
            texture?.Release();
            throw;
        }
    }

    // Only images read t2. Rectangles and glyphs between images stay in the same draw.
    private void DrawImageRuns(ReadOnlySpan<QuadPrimitive> quads, int start, int end, Globals globals)
    {
        int bound = 0;
        for (int i = start; i < end; i++)
        {
            ref readonly QuadPrimitive quad = ref quads[i];
            if (quad.Kind != QuadPrimitive.KindImage)
            {
                continue;
            }

            int id = BitConverter.SingleToInt32Bits(quad.BorderWidth);
            if (id == bound)
            {
                continue;
            }

            if (i > start)
            {
                Draw(4, (uint)(i - start));
                globals.FirstQuad = (uint)i;
                SetConstants(&globals, (uint)sizeof(Globals));
                start = i;
            }

            nint view = id == 0 ? _imageAtlasTexture!.Read : DdsView(id);
            PixelResources(2, &view, 1);
            bound = id;
        }

        if (end > start)
        {
            Draw(4, (uint)(end - start));
        }
    }
}
