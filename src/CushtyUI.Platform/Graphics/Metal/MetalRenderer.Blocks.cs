using CushtyUI.Imaging;
using CushtyUI.Rendering;

namespace CushtyUI.Graphics.Metal;

// Compressed pictures, drawn from the blocks they came in: a texture each, read in the image atlas's place.
internal sealed unsafe partial class MetalRenderer
{
    private BlockTextures<nint>? _blockTextures;
    private bool _hasBlockImages; // the frame's

    private BlockTextures<nint> BlockTextures =>
        _blockTextures ??= new(MakeBlockTexture, texture => ObjC.Release(ref texture));

    // Every Intel Mac's GPU reads these formats and only some of Apple's do, and macOS 10 has no way to ask.
    private static bool ReadsBlocks(nint device)
    {
        // A BOOL is the answer's low byte: the rest of the register can hold anything.
        bool canAsk = (byte)ObjC.Send(device, Sel.RespondsTo, Sel.ReadsBlocks) != 0;
        return canAsk && (byte)ObjC.Send(device, Sel.ReadsBlocks) != 0;
    }

    private nint MakeBlockTexture(ImageSource.BlockImage blocks)
    {
        const int Bc1 = 71; // the file's own numbers, which are DXGI's
        const int Bc3 = 77;
        nint format = blocks.Format switch
        {
            Bc1 => Mtl.FormatBc1,
            Bc3 => Mtl.FormatBc3,
            _ => Mtl.FormatBc7,
        };

        // The texture covers whole 4 by 4 blocks. The quad only shows the original dimensions.
        int width = (blocks.Width + 3) & ~3;
        int height = (blocks.Height + 3) & ~3;
        nint texture = 0;
        MakeTexture(ref texture, (uint)width, (uint)height, 1, format, target: false);
        fixed (byte* bytes = blocks.Blocks)
        {
            Upload(texture, bytes, blocks.RowBytes, blocks.Blocks.Length, 0, width, height);
        }

        return texture;
    }
}
