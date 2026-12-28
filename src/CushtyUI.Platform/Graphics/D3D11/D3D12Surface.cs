using System.Runtime.InteropServices;
using CushtyUI.Scene;
using static CushtyUI.Graphics.D3D11.Native;

namespace CushtyUI.Graphics.D3D11;

// Only an opted-in surface needs D3D12. Open its colour texture and timeline on the window's D3D11 device.
// The two queues take turns on the texture. Odd values finish a write, even values finish all reads of it.
internal sealed unsafe partial class D3D12Surface : IDisposable
{
    private const int FramesInFlight = 2;
    private const int FrameWaitMilliseconds = 5000;

    private IGpuSurface? _drawing;
    private nint _device, _queue, _list, _heap, _resource, _fence;
    private nint _context11, _fence11;
    private nuint _target;
    private readonly nint[] _allocators = new nint[FramesInFlight];
    private ulong _draws;
    private readonly AutoResetEvent _complete = new(false);
    public nint Read;

    [LibraryImport("d3d12.dll")]
    private static partial int D3D12CreateDevice(nint adapter, int level, Guid* id, nint* device);

    [StructLayout(LayoutKind.Sequential)]
    private struct ResourceDesc
    {
        public int Dimension;
        public ulong Alignment, Width;
        public uint Height;
        public ushort Depth, Mips;
        public int Format;
        public uint Samples, Quality;
        public int Layout, Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Transition
    {
        public int Type, Flags;
        public nint Resource;
        public int Subresource, Before, After;
    }

    public static D3D12Surface? TryCreate(Gpu gpu, uint width, uint height, IGpuSurface drawing)
    {
        var surface = new D3D12Surface();
        try
        {
            surface.Open(gpu, width, height);
            surface._drawing = drawing;
            return surface;
        }
        catch (Exception error) when (error is InvalidOperationException or DllNotFoundException
            or EntryPointNotFoundException)
        {
            // Older systems, adapters without D3D12, or drivers without shared textures/fences.
            surface.Dispose();
            return null;
        }
    }

    private void Open(Gpu gpu, uint width, uint height)
    {
        Guid dxgiId = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
        Guid deviceId = new("189819f1-1db6-4b57-be54-1821339b85f7");
        Guid device5Id = new("8ffde202-a0e7-45df-9e01-e837801b5ea0");
        Guid context4Id = new("917600da-f58c-4c33-98d8-3e15b390fa24");
        Check(Marshal.QueryInterface(gpu.Context, in context4Id, out _context11), "ID3D11DeviceContext4");
        Check(Marshal.QueryInterface(gpu.Device, in device5Id, out nint device5), "ID3D11Device5");
        nint dxgi = 0;
        nint adapter = 0;
        nint texture = 0;
        try
        {
            Check(Marshal.QueryInterface(gpu.Device, in dxgiId, out dxgi), "IDXGIDevice");
            var getAdapter = (delegate* unmanaged[Stdcall]<nint, nint*, int>)Table(dxgi)[7];
            Check(getAdapter(dxgi, &adapter), "GetAdapter");
            nint device;
            Check(D3D12CreateDevice(adapter, FeatureLevel11_0, &deviceId, &device), "D3D12CreateDevice");
            _device = device;
            CreateCommands();
            CreateTarget(width, height);
            const int OpenSharedFence = 67;
            const int OpenSharedResource1 = 48;
            Guid fenceId = new("affde9d1-1df7-4bb7-8a34-0f46251dab80");
            _fence11 = Share(_fence, device5, OpenSharedFence, fenceId);
            texture = Share(_resource, device5, OpenSharedResource1, Texture2DId);
            nint read;
            var createView = (delegate* unmanaged[Stdcall]<nint, nint, nint, nint*, int>)Table(gpu.Device)[7];
            Check(createView(gpu.Device, texture, 0, &read), "CreateShaderResourceView");
            Read = read;
        }
        finally
        {
            Release(ref texture);
            Release(ref adapter);
            Release(ref dxgi);
            Release(ref device5);
        }
    }

    private void CreateCommands()
    {
        Guid queueId = new("0ec870a6-5d7e-4c22-8cfc-5baae07616ed");
        Guid fenceId = new("0a753dcf-c4d8-4b91-adf6-be5a60d95a76");
        Guid allocatorId = new("6102dee4-af59-4b09-b999-b44d73f09b24");
        Guid listId = new("5b160d0f-ac1b-4185-8ba8-b3ae42a5a455");
        void** device = Table(_device);
        nint made;
        const int Direct = 0;
        const uint SharedFence = 1;
        int* direct = stackalloc int[4] { Direct, 0, 0, 0 };
        var createQueue = (delegate* unmanaged[Stdcall]<nint, int*, Guid*, nint*, int>)device[8];
        Check(createQueue(_device, direct, &queueId, &made), "CreateCommandQueue");
        _queue = made;
        var createFence = (delegate* unmanaged[Stdcall]<nint, ulong, uint, Guid*, nint*, int>)device[36];
        Check(createFence(_device, 0, SharedFence, &fenceId, &made), "CreateFence");
        _fence = made;
        var createAllocator = (delegate* unmanaged[Stdcall]<nint, int, Guid*, nint*, int>)device[9];
        for (int i = 0; i < _allocators.Length; i++)
        {
            Check(createAllocator(_device, Direct, &allocatorId, &made), "CreateCommandAllocator");
            _allocators[i] = made;
        }

        var createList = (delegate* unmanaged[Stdcall]<nint, uint, int, nint, nint, Guid*, nint*, int>)device[12];
        Check(createList(_device, 0, Direct, _allocators[0], 0, &listId, &made), "CreateCommandList");
        _list = made; // the first draw starts with this list already open
    }

    private void CreateTarget(uint width, uint height)
    {
        Guid resourceId = new("696442be-a72e-4059-bc79-5b5c98040fad");
        Guid heapId = new("8efb471d-616c-4f49-90f7-127bb763fa51");
        var desc = new ResourceDesc
        {
            Dimension = 3, // TEXTURE2D
            Width = width,
            Height = height,
            Depth = 1,
            Mips = 1,
            Format = FormatRgba8,
            Samples = 1,
            Flags = 0x21, // ALLOW_RENDER_TARGET | ALLOW_SIMULTANEOUS_ACCESS
        };
        const uint SharedHeap = 1;
        uint* properties = stackalloc uint[5] { 1, 0, 0, 1, 1 }; // default heap, node 0
        nint made;
        var create = (delegate* unmanaged[Stdcall]<nint, uint*, uint, ResourceDesc*, int, nint, Guid*, nint*, int>)
            Table(_device)[27];
        Check(create(_device, properties, SharedHeap, &desc, 0, 0, &resourceId, &made), "CreateCommittedResource");
        _resource = made;
        uint* descriptors = stackalloc uint[4] { 2, 1, 0, 0 }; // one CPU RTV
        var heap = (delegate* unmanaged[Stdcall]<nint, uint*, Guid*, nint*, int>)Table(_device)[14];
        Check(heap(_device, descriptors, &heapId, &made), "CreateDescriptorHeap");
        _heap = made;
        nuint target;
        ((delegate* unmanaged[Stdcall]<nint, nuint*, nuint*>)Table(_heap)[9])(_heap, &target);
        var view = (delegate* unmanaged[Stdcall]<nint, nint, nint, nuint, void>)Table(_device)[20];
        view(_device, _resource, 0, target);
        _target = target;
    }

    private nint Share(nint child, nint device5, int slot, Guid id)
    {
        const uint GenericAll = 0x10000000;
        nint handle;
        var share = (delegate* unmanaged[Stdcall]<nint, nint, nint, uint, nint, nint*, int>)Table(_device)[31];
        Check(share(_device, child, 0, GenericAll, 0, &handle), "CreateSharedHandle");
        try
        {
            nint opened;
            var open = (delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)Table(device5)[slot];
            Check(open(device5, handle, &id, &opened), "Opening a shared D3D12 object");
            return opened;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    // Draws start at zero. The next value after a write lets D3D11 finish sampling the same texture.
    private static ulong WriteFence(ulong draw) => (2 * draw) + 1;

    private void WaitForWrite(ulong value)
    {
        var completed = (delegate* unmanaged[Stdcall]<nint, ulong>)Table(_fence)[8];
        if (completed(_fence) < value)
        {
            var notify = (delegate* unmanaged[Stdcall]<nint, ulong, nint, int>)Table(_fence)[9];
            Check(notify(_fence, value, _complete.SafeWaitHandle.DangerousGetHandle()), "SetEventOnCompletion");
            if (!_complete.WaitOne(FrameWaitMilliseconds))
            {
                throw new InvalidOperationException("Timed out waiting for a D3D12 surface.");
            }
        }
    }

    public void Draw(in SurfaceDraw draw)
    {
        int slot = (int)(_draws % FramesInFlight);
        void** list = Table(_list);
        if (_draws > 0)
        {
            if (_draws >= FramesInFlight)
            {
                // Wait before reusing the allocator and the app's resources from the last draw in this slot.
                WaitForWrite(WriteFence(_draws - FramesInFlight));
            }

            nint allocator = _allocators[slot];
            Check(((delegate* unmanaged[Stdcall]<nint, int>)Table(allocator)[8])(allocator), "Reset allocator");
            Check(((delegate* unmanaged[Stdcall]<nint, nint, nint, int>)list[10])(_list, allocator, 0), "Reset list");
        }

        const int RenderTarget = 4;
        var barrier = new Transition { Resource = _resource, After = RenderTarget };
        var transition = (delegate* unmanaged[Stdcall]<nint, uint, Transition*, void>)list[26];
        transition(_list, 1, &barrier);
        float* clear = stackalloc float[4] { 0, 0, 0, 0 };
        ((delegate* unmanaged[Stdcall]<nint, nuint, float*, uint, nint, void>)list[48])(_list, _target, clear, 0, 0);
        var frame = new GpuSurfaceFrame(GpuSurfaceApi.D3D12, draw, slot, _device, _list, (ulong)_resource, _target);
        _drawing!.Draw(frame);
        barrier.Before = RenderTarget;
        barrier.After = 0; // COMMON for D3D11
        transition(_list, 1, &barrier);
        Check(((delegate* unmanaged[Stdcall]<nint, int>)list[9])(_list), "Close command list");

        const int Signal11 = 147, Wait11 = 148, Signal12 = 14, Wait12 = 15;
        ulong ready = WriteFence(_draws);
        if (_draws > 0)
        {
            // Fence all previous samples, including frames where the cached surface wasn't redrawn.
            ulong read = ready - 1;
            Sync(_context11, Signal11, _fence11, read);
            ((delegate* unmanaged[Stdcall]<nint, void>)Table(_context11)[111])(_context11); // Flush
            Sync(_queue, Wait12, _fence, read);
        }

        nint commands = _list;
        ((delegate* unmanaged[Stdcall]<nint, uint, nint*, void>)Table(_queue)[10])(_queue, 1, &commands);
        Sync(_queue, Signal12, _fence, ready);
        _draws++;
        Sync(_context11, Wait11, _fence11, ready);
    }

    private static void Sync(nint queue, int slot, nint fence, ulong value)
    {
        var sync = (delegate* unmanaged[Stdcall]<nint, nint, ulong, int>)Table(queue)[slot];
        Check(sync(queue, fence, value), "Synchronising a D3D12 surface");
    }

    public void Dispose()
    {
        try
        {
            if (_draws > 0)
            {
                WaitForWrite(WriteFence(_draws - 1));
            }

            _drawing?.Dispose();
        }
        finally
        {
            _complete.Dispose();
            Release(ref Read);
            Release(ref _fence11);
            Release(ref _context11);
            Release(ref _list);
            for (int i = 0; i < _allocators.Length; i++)
            {
                Release(ref _allocators[i]);
            }

            Release(ref _heap);
            Release(ref _resource);
            Release(ref _fence);
            Release(ref _queue);
            Release(ref _device);
        }
    }
}
