using System.Runtime.InteropServices;
using CushtyUI.Rendering;

namespace CushtyUI.Graphics.D3D11;

// The immediate context's calls, the swapchain, and reading a frame back.
internal sealed unsafe partial class D3D11Renderer
{
    private const uint SwapChainBuffers = 2;
    private const uint WaitableSwapChain = 0x40;
    private const uint TearingSwapChain = 0x800;
    private const uint PresentWithTearing = 0x200;
    private const uint FrameWaitMilliseconds = 1000;

    private nint Context => _gpu!.Context;

    private void SetTarget(nint target)
    {
        nint context = Context;
        ((delegate* unmanaged[Stdcall]<nint, uint, nint*, nint, void>)Native.Table(context)[33])(
            context, 1, &target, 0);
    }

    private void ClearTarget(nint target, ColorF clear)
    {
        nint context = Context;
        float* colour = stackalloc float[4] { clear.R * clear.A, clear.G * clear.A, clear.B * clear.A, clear.A };
        ((delegate* unmanaged[Stdcall]<nint, nint, float*, void>)Native.Table(context)[50])(context, target, colour);
    }

    private void SetViewport(float width, float height)
    {
        nint context = Context;
        var viewport = new Native.Viewport { Width = width, Height = height, MaxDepth = 1 };
        ((delegate* unmanaged[Stdcall]<nint, uint, Native.Viewport*, void>)Native.Table(context)[44])(
            context, 1, &viewport);
    }

    private void SetScissor(int x0, int y0, int x1, int y1)
    {
        nint context = Context;
        var scissor = new Native.Rect { Left = x0, Top = y0, Right = x1, Bottom = y1 };
        ((delegate* unmanaged[Stdcall]<nint, uint, Native.Rect*, void>)Native.Table(context)[45])(
            context, 1, &scissor);
    }

    private void SetProgram(nint vertex, nint pixel, bool blend, int topology)
    {
        nint context = Context;
        void** table = Native.Table(context);
        ((delegate* unmanaged[Stdcall]<nint, nint, nint, uint, void>)table[11])(context, vertex, 0, 0);
        ((delegate* unmanaged[Stdcall]<nint, nint, nint, uint, void>)table[9])(context, pixel, 0, 0);
        ((delegate* unmanaged[Stdcall]<nint, int, void>)table[24])(context, topology);
        ((delegate* unmanaged[Stdcall]<nint, nint, void>)table[43])(context, _rasterizer);
        ((delegate* unmanaged[Stdcall]<nint, nint, float*, uint, void>)table[35])(
            context, blend ? _blend : 0, null, 0xFFFFFFFF);
    }

    // The one small buffer both stages read, filled once a pass.
    private void SetConstants(void* data, uint bytes)
    {
        nint context = Context;
        void** table = Native.Table(context);
        Native.Mapped mapped;
        int result = ((delegate* unmanaged[Stdcall]<nint, nint, uint, int, uint, Native.Mapped*, int>)table[14])(
            context, _constants, 0, Native.MapWriteDiscard, 0, &mapped);
        if (result < 0)
        {
            _lossReason ??= $"Map failed: 0x{result:X8}";
            return;
        }

        Buffer.MemoryCopy(data, mapped.Data, ConstantBytes, bytes);
        ((delegate* unmanaged[Stdcall]<nint, nint, uint, void>)table[15])(context, _constants, 0);
        nint constants = _constants;
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)table[7])(context, 0, 1, &constants);
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)table[16])(context, 0, 1, &constants);
    }

    private void PixelResources(uint start, nint* views, uint count)
    {
        nint context = Context;
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)Native.Table(context)[8])(
            context, start, count, views);
    }

    private void PixelSamplers(nint* samplers, uint count)
    {
        nint context = Context;
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)Native.Table(context)[10])(
            context, 0, count, samplers);
    }

    private void VertexResources(nint* views, uint count)
    {
        nint context = Context;
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)Native.Table(context)[25])(
            context, 0, count, views);
    }

    private void Draw(uint vertices, uint instances)
    {
        nint context = Context;
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, uint, uint, void>)Native.Table(context)[21])(
            context, vertices, instances, 0, 0);
    }

    private void Upload(nint resource, Native.Box box, void* data, uint rowBytes)
    {
        nint context = Context;
        ((delegate* unmanaged[Stdcall]<nint, nint, uint, Native.Box*, void*, uint, uint, void>)
            Native.Table(context)[48])(context, resource, 0, &box, data, rowBytes, 0);
    }

    private void UploadBuffer<T>(in StructuredBuffer buffer, ReadOnlySpan<T> items) where T : unmanaged
    {
        if (items.IsEmpty)
        {
            return;
        }

        fixed (T* data = items)
        {
            var box = new Native.Box { Right = (uint)(items.Length * sizeof(T)), Bottom = 1, Back = 1 };
            Upload(buffer.Resource, box, data, 0);
        }
    }

    private void Flush()
    {
        nint context = Context;
        ((delegate* unmanaged[Stdcall]<nint, void>)Native.Table(context)[111])(context);
    }

    private void ClearState()
    {
        nint context = Context;
        ((delegate* unmanaged[Stdcall]<nint, void>)Native.Table(context)[110])(context);
    }

    // The top left part of a texture that may be bigger.
    private void CopyTo(nint target, nint source, uint width, uint height)
    {
        nint context = Context;
        var box = new Native.Box { Right = width, Bottom = height, Back = 1 };
        ((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, uint, nint, uint, Native.Box*, void>)
            Native.Table(context)[46])(context, target, 0, 0, 0, 0, source, 0, &box);
    }

    // ---- Size and the swapchain --------------------

    public void Resize(int pixelWidth, int pixelHeight)
    {
        uint width = Math.Min((uint)Math.Max(0, pixelWidth), MaxTextureSide);
        uint height = Math.Min((uint)Math.Max(0, pixelHeight), MaxTextureSide);
        bool alreadyAtSize = width == _width && height == _height;
        if (width == _wantWidth && height == _wantHeight && (_needsReconfigure || alreadyAtSize))
        {
            return;
        }

        _wantWidth = width;
        _wantHeight = height;
        if (!_inFrame)
        {
            _width = width;
            _height = height;
        }

        _needsReconfigure = true;
    }

    private void ConfigureTarget()
    {
        _needsReconfigure = false;
        _width = _wantWidth;
        _height = _wantHeight;
        if (_width == 0 || _height == 0)
        {
            return;
        }

        if (IsOffscreen)
        {
            MakeTexture(ref _targetTexture, _width, _height, 1, _format, target: true);
            return;
        }

        if (_swapChain == 0)
        {
            CreateSwapChain();
        }
        else
        {
            // Its buffers are resized only once nothing refers to them.
            ClearState();
            Native.Release(ref _backBuffer);
            Flush();
            int result = ((delegate* unmanaged[Stdcall]<nint, uint, uint, uint, int, uint, int>)
                Native.Table(_swapChain)[13])(_swapChain, 0, _width, _height, 0, _swapChainFlags);
            if (result < 0)
            {
                _lossReason = $"ResizeBuffers failed: 0x{result:X8}";
                return;
            }
        }

        nint texture = WindowTexture();
        _backBuffer = CreateTargetView(texture, null);
        Native.Release(ref texture);
    }

    private nint WindowTexture()
    {
        nint texture;
        Guid id = Native.Texture2DId;
        Native.Check(
            ((delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)Native.Table(_swapChain)[9])(
                _swapChain, 0, &id, &texture),
            "GetBuffer");
        return texture;
    }

    private void CreateSwapChain()
    {
        const uint RenderTargetOutput = 0x20;
        const int Stretch = 0;
        const int ScalingNone = 1;
        const int Premultiplied = 1; // DXGI_ALPHA_MODE_PREMULTIPLIED
        const int FlipDiscard = 4;
        const uint NoWindowChanges = 1;
        const uint NoAltEnter = 2;
        nint factory = _gpu!.Factory;
        bool seeThrough = _native.SeeThrough;
        _tears = _pacing == PresentPacing.Immediate && !seeThrough && Native.AllowsTearing(factory);
        _swapChainFlags = WaitableSwapChain | (_tears ? TearingSwapChain : 0);
        var desc = new Native.SwapChainDesc
        {
            Width = _width,
            Height = _height,
            Format = _format,
            SampleCount = 1,
            Usage = RenderTargetOutput,
            BufferCount = SwapChainBuffers,
            Scaling = seeThrough ? Stretch : ScalingNone, // the one kind there is for a composed swapchain
            SwapEffect = FlipDiscard,
            AlphaMode = seeThrough ? Premultiplied : 0,
            Flags = _swapChainFlags,
        };
        nint made;
        if (seeThrough)
        {
            Native.Check(
                ((delegate* unmanaged[Stdcall]<nint, nint, Native.SwapChainDesc*, nint, nint*, int>)
                    Native.Table(factory)[24])(factory, _gpu.Device, &desc, 0, &made),
                "CreateSwapChainForComposition");
        }
        else
        {
            Native.Check(
                ((delegate* unmanaged[Stdcall]<nint, nint, nint, Native.SwapChainDesc*, nint, nint, nint*, int>)
                    Native.Table(factory)[15])(factory, _gpu.Device, _native.Window, &desc, 0, 0, &made),
                "CreateSwapChainForHwnd");
        }

        Guid id = Native.SwapChain2Id;
        Native.Check(Marshal.QueryInterface(made, in id, out _swapChain), "IDXGISwapChain2");
        Native.Release(ref made);
        _ = ((delegate* unmanaged[Stdcall]<nint, nint, uint, int>)Native.Table(factory)[8])(
            factory, _native.Window, NoWindowChanges | NoAltEnter);
        Native.Check(
            ((delegate* unmanaged[Stdcall]<nint, uint, int>)Native.Table(_swapChain)[31])(
                _swapChain, FramesInFlight),
            "SetMaximumFrameLatency");
        _frameReady = ((delegate* unmanaged[Stdcall]<nint, nint>)Native.Table(_swapChain)[33])(_swapChain);
        _frameTaken = false;
        if (seeThrough)
        {
            _composition = new WindowComposition(_native.Window, _swapChain);
        }
    }

    private void ReleaseSwapChain()
    {
        _composition?.Dispose();
        _composition = null;
        Native.Release(ref _backBuffer);
        if (_frameReady != 0)
        {
            _ = Native.CloseHandle(_frameReady);
            _frameReady = 0;
        }

        Native.Release(ref _swapChain);
    }

    // ---- Starting and ending a frame ---------------

    public FrameStatus BeginFrame()
    {
        if (_lossReason == null && _needsReconfigure)
        {
            ConfigureTarget();
        }

        if (_lossReason != null)
        {
            return FrameStatus.DeviceLost;
        }

        if (_width == 0 || _height == 0)
        {
            return FrameStatus.Skipped;
        }

        if (IsOffscreen)
        {
            WaitForQuery(_frameCursor);
        }
        else if (!_frameTaken)
        {
            _ = Native.WaitForSingleObject(_frameReady, FrameWaitMilliseconds);
            _frameTaken = true;
        }

        _inFrame = true;
        return FrameStatus.Presented;
    }

    private bool IsFinished(int query)
    {
        const int NotYet = 1;
        nint context = Context;
        int done = 0;
        int result = ((delegate* unmanaged[Stdcall]<nint, nint, void*, uint, uint, int>)Native.Table(context)[29])(
            context, _frameQueries[query], &done, sizeof(int), 0);
        return result != NotYet;
    }

    private void WaitForQuery(int query)
    {
        if (!_frameQueued[query])
        {
            return;
        }

        var spinner = new SpinWait();
        while (!IsFinished(query))
        {
            spinner.SpinOnce();
        }

        _frameQueued[query] = false;
    }

    private void QueueOffscreenFrame()
    {
        nint context = Context;
        ((delegate* unmanaged[Stdcall]<nint, nint, void>)Native.Table(context)[28])(
            context, _frameQueries[_frameCursor]);
        Flush();
        _frameQueued[_frameCursor] = true;
        _frameCursor = (_frameCursor + 1) % FramesInFlight;
    }

    private void CopySceneToWindow()
    {
        SetTarget(0);
        nint texture = WindowTexture();
        CopyTo(texture, _sceneTexture!.Resource, _width, _height);
        Native.Release(ref texture);
    }

    private void Present()
    {
        uint interval = _pacing == PresentPacing.Fifo ? 1u : 0u;
        int result = ((delegate* unmanaged[Stdcall]<nint, uint, uint, int>)Native.Table(_swapChain)[8])(
            _swapChain, interval, _tears ? PresentWithTearing : 0);
        _frameTaken = false;
        if (result < 0)
        {
            nint device = _gpu!.Device;
            int reason = ((delegate* unmanaged[Stdcall]<nint, int>)Native.Table(device)[39])(device);
            _lossReason = $"Present failed: 0x{result:X8}, device 0x{reason:X8}";
        }
    }

    public void ReadPixels(Span<byte> rgba)
    {
        if (!IsOffscreen)
        {
            throw new InvalidOperationException("ReadPixels needs an offscreen renderer.");
        }

        if (_targetTexture is null or { Resource: 0 })
        {
            throw new InvalidOperationException("Nothing has been rendered.");
        }

        int rowBytes = (int)_width * 4;
        if (rgba.Length < rowBytes * (int)_height)
        {
            throw new ArgumentException("Buffer too small.", nameof(rgba));
        }

        if (_download == 0 || _downloadWidth != _width || _downloadHeight != _height)
        {
            Native.Release(ref _download);
            var desc = new Native.TextureDesc
            {
                Width = _width,
                Height = _height,
                MipLevels = 1,
                ArraySize = 1,
                Format = _format,
                SampleCount = 1,
                Usage = Native.UsageStaging,
                Cpu = Native.CpuRead,
            };
            _download = CreateTextureResource(&desc);
            _downloadWidth = _width;
            _downloadHeight = _height;
        }

        CopyTo(_download, _targetTexture.Resource, _width, _height);
        nint context = Context;
        void** table = Native.Table(context);
        Native.Mapped mapped;
        Native.Check(
            ((delegate* unmanaged[Stdcall]<nint, nint, uint, int, uint, Native.Mapped*, int>)table[14])(
                context, _download, 0, Native.MapRead, 0, &mapped),
            "Map(readback)");
        for (int y = 0; y < (int)_height; y++)
        {
            new ReadOnlySpan<byte>(mapped.Data + (y * mapped.RowPitch), rowBytes)
                .CopyTo(rgba.Slice(y * rowBytes, rowBytes));
        }

        ((delegate* unmanaged[Stdcall]<nint, nint, uint, void>)table[15])(context, _download, 0);
    }
}
