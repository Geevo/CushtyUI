using CushtyUI.Imaging;
using CushtyUI.Rendering;

namespace CushtyUI.Graphics.Vulkan;

// Compressed pictures, drawn from the blocks they came in: a texture each, read in the image atlas's place.
internal sealed unsafe partial class VulkanRenderer
{
    private const uint PictureSetsAPool = 16;

    private readonly List<ulong> _picturePools = [];
    private uint _pictureSetsLeft; // in the last pool
    private int _blockQuads; // the frame's that show a compressed picture

    private BlockTextures<Texture> BlockTextures => field ??= new(MakeBlockTexture, Retire);

    private Texture MakeBlockTexture(ImageSource.BlockImage blocks)
    {
        const int Bc1 = 71; // the file's own numbers, which are DXGI's
        const int Bc3 = 77;
        int format = blocks.Format switch
        {
            Bc1 => Vk.FormatBc1,
            Bc3 => Vk.FormatBc3,
            _ => Vk.FormatBc7,
        };

        // The texture covers whole 4 by 4 blocks. The quad only shows the original dimensions.
        uint width = (uint)(blocks.Width + 3) & ~3u;
        uint height = (uint)(blocks.Height + 3) & ~3u;
        Texture? texture = null;
        MakeTexture(ref texture, width, height, 1, format, target: false);
        byte* staging = Stage((ulong)blocks.Blocks.Length, out ulong buffer, out ulong offset);
        blocks.Blocks.CopyTo(new Span<byte>(staging, blocks.Blocks.Length));
        var copy = new BufferImageCopy { BufferOffset = offset, Width = width, Height = height };
        LayOut(texture!, Vk.LayoutCopyTarget);
        Vk.CmdCopyBufferToImage(Commands, buffer, texture!.Image, Vk.LayoutCopyTarget, 1, &copy);
        LayOut(texture, Vk.LayoutRead);
        return texture;
    }

    // A frame's quad sets are written before it's drawn, so a picture between others needs one of its own.
    private ulong PictureSet(Texture picture, int depth)
    {
        FrameSlot slot = _slots[_slotCursor];
        if (slot.PictureSetsUsed == slot.PictureSets.Count)
        {
            slot.PictureSets.Add(MakePictureSet());
        }

        ulong set = slot.PictureSets[slot.PictureSetsUsed++];
        DescribeQuads(set, picture, LayerSource(depth));
        return set;
    }

    private ulong MakePictureSet()
    {
        if (_pictureSetsLeft == 0)
        {
            _picturePools.Add(MakeQuadPool(_gpu!, PictureSetsAPool));
            _pictureSetsLeft = PictureSetsAPool;
        }

        _pictureSetsLeft--;
        return MakeSet(_picturePools[^1], _programs!.QuadSetLayout);
    }

    private static ulong MakeQuadPool(Gpu gpu, uint sets)
    {
        const int Kinds = 2;
        DescriptorPoolSize* sizes = stackalloc DescriptorPoolSize[Kinds];
        sizes[0] = new DescriptorPoolSize { Type = Vk.DescriptorStorage, Count = sets * Programs.QuadBuffers };
        sizes[1] = new DescriptorPoolSize { Type = Vk.DescriptorImage, Count = sets * Programs.QuadTextures };
        var info = new DescriptorPoolInfo { MaxSets = sets, SizeCount = Kinds, Sizes = sizes };
        ulong pool;
        Vk.Check(Vk.CreateDescriptorPool(gpu.Device, &info, 0, &pool), "vkCreateDescriptorPool");
        return pool;
    }

    private void ReleasePictureSets()
    {
        foreach (ulong pool in _picturePools)
        {
            Vk.DestroyDescriptorPool(_gpu!.Device, pool, 0);
        }

        _picturePools.Clear();
        _pictureSetsLeft = 0;
        foreach (FrameSlot slot in _slots)
        {
            slot.PictureSets.Clear();
            slot.PictureSetsUsed = 0;
        }
    }
}
