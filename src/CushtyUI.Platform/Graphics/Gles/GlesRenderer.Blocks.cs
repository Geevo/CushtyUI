using CushtyUI.Imaging;
using CushtyUI.Rendering;

namespace CushtyUI.Graphics.Gles;

// Compressed pictures, drawn from the blocks they came in: a texture each, read in the image atlas's place.
internal sealed unsafe partial class GlesRenderer
{
    private BlockTextures<GlesTexture>? _blockTextures;
    private bool _hasBlockImages; // the frame's

    private BlockTextures<GlesTexture> BlockTextures =>
        _blockTextures ??= new(MakeBlockTexture, texture => texture.Release());

    private static GlesTexture MakeBlockTexture(ImageSource.BlockImage blocks)
    {
        const int Bc1 = 71; // the file's own numbers, which are DXGI's
        const int Bc3 = 77;
        uint format = blocks.Format switch
        {
            Bc1 => Gl.Bc1,
            Bc3 => Gl.Bc3,
            _ => Gl.Bc7,
        };

        // The texture covers whole 4 by 4 blocks. The quad only shows the original dimensions.
        int width = (blocks.Width + 3) & ~3;
        int height = (blocks.Height + 3) & ~3;
        GlesTexture? texture = null;
        MakeTexture(ref texture, (uint)width, (uint)height, format, target: false);
        fixed (byte* bytes = blocks.Blocks)
        {
            Gl.CompressedTexSubImage2D(
                Gl.Texture2D, 0, 0, 0, width, height, format, blocks.Blocks.Length, bytes);
        }

        return texture!;
    }
}
