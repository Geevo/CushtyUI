using CushtyUI.Imaging;
using CushtyUI.Rendering;

namespace CushtyUI.Graphics.D3D11;

internal sealed unsafe partial class D3D11Renderer
{
    private BlockTextures<Texture> BlockTextures => field ??= new(MakeBlockTexture, texture => texture.Release());

    private Texture MakeBlockTexture(ImageSource.BlockImage blocks)
    {
        // The texture covers whole 4 by 4 blocks. The quad only shows the original dimensions.
        uint width = (uint)(blocks.Width + 3) & ~3u;
        uint height = (uint)(blocks.Height + 3) & ~3u;
        Texture? texture = null;
        try
        {
            MakeTexture(ref texture, width, height, 1, blocks.Format, target: false);
            var box = new Native.Box { Right = width, Bottom = height, Back = 1 };
            fixed (byte* data = blocks.Blocks)
            {
                Upload(texture!.Resource, box, data, (uint)blocks.RowBytes);
            }

            return texture;
        }
        catch
        {
            texture?.Release();
            throw;
        }
    }
}
