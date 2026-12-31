using CushtyUI.Rendering;
using CushtyUI.Text;

namespace CushtyUI.Graphics.Vulkan;

/// <summary>A buffer in memory the CPU sees, and where it sees it.</summary>
internal unsafe struct HostBuffer
{
    public ulong Buffer, Memory, Size;
    public byte* Data;
}

/// <summary>An image with its memory, the views it's used by and how it's laid out now.</summary>
internal sealed class Texture
{
    public ulong Image;
    public ulong Memory; // 0 for a swapchain's, which owns its own
    public ulong Read;
    public ulong[] Views = []; // one a layer, with a framebuffer each, for one drawn into
    public ulong[] Framebuffers = [];
    public int[] Layouts = []; // one a layer
    public uint Width, Height;

    // For an atlas: the page it's of, and that page's Taken when it last had all of it.
    public AtlasPage? Page;
    public int Taken;
}

internal enum RetiredKind : byte
{
    Framebuffer,
    View,
    Image,
    Buffer,
    Memory,
    Semaphore,
    Swapchain,
}

/// <summary>Something let go of while a frame on the GPU may still use it.</summary>
internal readonly record struct Retired(RetiredKind Kind, ulong Handle);

/// <summary>What one frame in flight has to itself: its commands, the buffers it reads and what it let go of.</summary>
internal sealed class FrameSlot
{
    public ulong Pool;
    public nint Commands;
    public ulong Finished;
    public ulong ImageReady;
    public bool Queued;

    public HostBuffer Data;
    public HostBuffer Staging;
    public ulong StagingUsed;

    public ulong VertexSet;
    public ulong ConstantSet;
    public readonly ulong[] QuadSets = new ulong[FramePlan.MaxLayerDepths + 1]; // one for each target's depth
    public readonly List<ulong> PictureSets = []; // one for each run of quads showing a compressed picture
    public int PictureSetsUsed;
    public readonly ulong[] BlurSets = new ulong[FramePlan.PassesPerSegment];

    public List<(IGpuSurface Drawing, ulong Pool)>? RetiredSurfaces;
    public readonly List<Retired> Retired = new(64);
}
