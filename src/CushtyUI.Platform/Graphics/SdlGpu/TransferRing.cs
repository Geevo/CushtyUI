using System.Runtime.CompilerServices;

namespace CushtyUI.Graphics.SdlGpu;

/// <summary>
/// Per-frame upload staging buffer backed by a cycled <c>SDL_GPUTransferBuffer</c>.
/// Each frame maps the buffer once with <c>cycle = true</c>, appends all buffer and texture uploads
/// with proper alignment (16 B for storage buffers, 512 B offset + 256 B row pitch for D3D12 textures),
/// unmaps once, and records every copy into a single <c>SDL_BeginGPUCopyPass</c>. Steady state allocates 0 B.
/// </summary>
internal sealed unsafe class TransferRing : IDisposable
{
    private nint _device;
    private nint _buffer;
    private uint _capacity;
    private byte* _mapped;
    private uint _offset;

    public int Growths { get; private set; }

    // What a staged texture row's length is rounded up to: 256 B, D3D12's pitch, which spares its driver a copy; one
    // byte, rows packed tight, on Metal, where SDL copies to a texture with the region's own width as the pitch and
    // takes no other, so a padded row would land as the start of the next.
    private readonly uint _rowAlignment;

    public TransferRing(nint device, bool tightRows, uint initialCapacity = 256 * 1024)
    {
        _device = device;
        _rowAlignment = tightRows ? 1u : 256u;
        Allocate(initialCapacity);
    }

    /// <summary>The bytes a staged texture row takes, with its padding.</summary>
    public uint RowPitch(int width, int bytesPerPixel) => AlignUp((uint)(width * bytesPerPixel), _rowAlignment);

    private void Allocate(uint size)
    {
        if (_buffer != 0)
        {
            SdlGpu.SDL_ReleaseGPUTransferBuffer(_device, _buffer);
            _buffer = 0;
        }

        var info = new SdlGpuTransferBufferCreateInfo
        {
            Usage = SdlGpuTransferBufferUsage.Upload,
            Size = size,
        };
        _buffer = SdlGpu.SDL_CreateGPUTransferBuffer(_device, &info);
        if (_buffer == 0)
        {
            throw new InvalidOperationException("SDL_CreateGPUTransferBuffer failed: " + SdlGpu.GetError());
        }

        _capacity = size;
    }

    public void EnsureCapacity(uint needed)
    {
        if (needed <= _capacity)
        {
            return;
        }

        uint next = Math.Max(256u * 1024u, _capacity);
        while (next < needed)
        {
            next *= 2;
        }

        Growths++;
        Allocate(next);
    }

    public void BeginFrame(uint totalBytesNeeded)
    {
        EnsureCapacity(totalBytesNeeded);
        _mapped = (byte*)SdlGpu.SDL_MapGPUTransferBuffer(_device, _buffer, cycle: 1);
        if (_mapped == null)
        {
            throw new InvalidOperationException("SDL_MapGPUTransferBuffer failed: " + SdlGpu.GetError());
        }

        _offset = 0;
    }

    public uint StageBytes(void* source, uint byteCount, uint alignment = 16)
    {
        uint aligned = AlignUp(_offset, alignment);
        Unsafe.CopyBlockUnaligned(_mapped + aligned, source, byteCount);
        _offset = aligned + byteCount;
        return aligned;
    }

    /// <summary>
    /// Stages a 2D pixel sub-rect from <paramref name="pixels"/> (row stride <paramref name="sourceRowBytes"/>)
    /// with 512-byte offset alignment and 256-byte row pitch (D3D12 optimal; zero driver temp copy).
    /// </summary>
    public uint StageTextureRect(
        byte[] pixels,
        int sourceStridePixels,
        int bytesPerPixel,
        int x,
        int y,
        int width,
        int height,
        out uint pixelsPerRow)
    {
        uint aligned = AlignUp(_offset, 512);
        uint rowBytes = (uint)(width * bytesPerPixel);
        uint alignedRowBytes = RowPitch(width, bytesPerPixel);
        pixelsPerRow = alignedRowBytes / (uint)bytesPerPixel;
        uint sourceRowBytes = (uint)(sourceStridePixels * bytesPerPixel);
        fixed (byte* srcBase = pixels)
        {
            byte* src = srcBase + (y * sourceRowBytes) + (x * bytesPerPixel);
            byte* dst = _mapped + aligned;
            for (int row = 0; row < height; row++)
            {
                Unsafe.CopyBlockUnaligned(dst + (row * alignedRowBytes), src + (row * sourceRowBytes), rowBytes);
            }
        }

        _offset = aligned + (alignedRowBytes * (uint)height);
        return aligned;
    }

    public nint BufferHandle => _buffer;

    public void EndFrame()
    {
        if (_mapped != null)
        {
            SdlGpu.SDL_UnmapGPUTransferBuffer(_device, _buffer);
            _mapped = null;
        }
    }

    public static uint AlignUp(uint value, uint alignment) => (value + alignment - 1) & ~(alignment - 1);

    public void Dispose()
    {
        EndFrame();
        if (_buffer != 0 && _device != 0)
        {
            SdlGpu.SDL_ReleaseGPUTransferBuffer(_device, _buffer);
            _buffer = 0;
        }

        _device = 0;
    }
}
