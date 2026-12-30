using System.Runtime.InteropServices;
using CushtyUI.Rendering;
using CushtyUI.Scene;

namespace CushtyUI.Graphics.D3D11;

// What the renderer makes on its device (shaders, states, buffers, textures), and letting go of it.
internal sealed unsafe partial class D3D11Renderer
{
    private const uint ConstantBytes = 32;

    private void CreateDeviceResources(AdapterUse use)
    {
        _gpu = TakeDevice(IsOffscreen, use);
        _gpuUse = use;
        _format = IsOffscreen ? Native.FormatRgba8 : Native.FormatBgra8;
        _quadVertex = CreateShader("quad.vert", vertex: true);
        _quadPixel = CreateShader("quad.frag", vertex: false);
        CreateStates();
        CreateLayerBasics();
        CreateBackdropBasics();
        CreateAtlas(ref _atlasTexture, 1, Native.FormatR8);
        CreateAtlas(ref _colorAtlasTexture, 1, Native.FormatBgra8);
        CreateAtlas(ref _imageAtlasTexture, 1, Native.FormatRgba8);
        EnsureTransformCapacity(16);
        EnsureQuadCapacity(256);
    }

    private void CreateStates()
    {
        nint device = _gpu!.Device;
        const int One = 2;
        const int OneMinusSourceAlpha = 6;
        const int Add = 1;
        var blend = new Native.BlendDesc
        {
            Enable = 1,
            Source = One,
            Destination = OneMinusSourceAlpha,
            Op = Add,
            SourceAlpha = One,
            DestinationAlpha = OneMinusSourceAlpha,
            AlphaOp = Add,
            WriteMask = 0xF,
        };
        nint made;
        Native.Check(
            ((delegate* unmanaged[Stdcall]<nint, Native.BlendDesc*, nint*, int>)Native.Table(device)[20])(
                device, &blend, &made),
            "CreateBlendState");
        _blend = made;

        const int Solid = 3;
        const int NoCulling = 1;
        var rasterizer = new Native.RasterizerDesc { Fill = Solid, Cull = NoCulling, DepthClip = 1, Scissor = 1 };
        Native.Check(
            ((delegate* unmanaged[Stdcall]<nint, Native.RasterizerDesc*, nint*, int>)Native.Table(device)[22])(
                device, &rasterizer, &made),
            "CreateRasterizerState");
        _rasterizer = made;

        const int Nearest = 0;
        const int Linear = 0x14;
        _nearestSampler = CreateSampler(Nearest);
        _linearSampler = CreateSampler(Linear);

        var constants = new Native.BufferDesc
        {
            ByteWidth = ConstantBytes,
            Usage = Native.UsageDynamic,
            Bind = Native.BindConstantBuffer,
            Cpu = Native.CpuWrite,
        };
        _constants = CreateBuffer(&constants);

        var query = default(Native.QueryDesc);
        for (int i = 0; i < FramesInFlight; i++)
        {
            Native.Check(
                ((delegate* unmanaged[Stdcall]<nint, Native.QueryDesc*, nint*, int>)Native.Table(device)[24])(
                    device, &query, &made),
                "CreateQuery");
            _frameQueries[i] = made;
            _frameQueued[i] = false;
        }
    }

    private nint CreateSampler(int filter)
    {
        const int Clamp = 3;
        const int Never = 1;
        var desc = new Native.SamplerDesc
        {
            Filter = filter,
            AddressU = Clamp,
            AddressV = Clamp,
            AddressW = Clamp,
            MaxAnisotropy = 1,
            Comparison = Never,
            MaxLod = 32,
        };
        nint device = _gpu!.Device;
        nint sampler;
        Native.Check(
            ((delegate* unmanaged[Stdcall]<nint, Native.SamplerDesc*, nint*, int>)Native.Table(device)[23])(
                device, &desc, &sampler),
            "CreateSamplerState");
        return sampler;
    }

    private nint CreateShader(string name, bool vertex)
    {
        using Stream stream = typeof(D3D11Renderer).Assembly.GetManifestResourceStream($"Shaders/{name}.dxbc")
            ?? throw new InvalidOperationException($"Embedded shader '{name}' not found.");
        byte[] code = new byte[stream.Length];
        stream.ReadExactly(code);
        nint device = _gpu!.Device;
        nint shader;
        fixed (byte* bytes = code)
        {
            var make = (delegate* unmanaged[Stdcall]<nint, byte*, nuint, nint, nint*, int>)
                Native.Table(device)[vertex ? 12 : 15];
            Native.Check(make(device, bytes, (nuint)code.Length, 0, &shader), $"Making shader {name}");
        }

        return shader;
    }

    private nint CreateBuffer(Native.BufferDesc* desc)
    {
        nint device = _gpu!.Device;
        nint buffer;
        Native.Check(
            ((delegate* unmanaged[Stdcall]<nint, Native.BufferDesc*, nint, nint*, int>)Native.Table(device)[3])(
                device, desc, 0, &buffer),
            "CreateBuffer");
        return buffer;
    }

    private nint CreateReadView(nint resource)
    {
        nint device = _gpu!.Device;
        nint view;
        Native.Check(
            ((delegate* unmanaged[Stdcall]<nint, nint, nint, nint*, int>)Native.Table(device)[7])(
                device, resource, 0, &view),
            "CreateShaderResourceView");
        return view;
    }

    private nint CreateTargetView(nint resource, Native.TargetViewDesc* desc)
    {
        nint device = _gpu!.Device;
        nint view;
        Native.Check(
            ((delegate* unmanaged[Stdcall]<nint, nint, Native.TargetViewDesc*, nint*, int>)Native.Table(device)[9])(
                device, resource, desc, &view),
            "CreateRenderTargetView");
        return view;
    }

    private StructuredBuffer CreateStructuredBuffer(uint count, int stride)
    {
        var desc = new Native.BufferDesc
        {
            ByteWidth = count * (uint)stride,
            Usage = Native.UsageDefault,
            Bind = Native.BindShaderResource,
            Misc = Native.MiscStructured,
            Stride = (uint)stride,
        };
        nint buffer = CreateBuffer(&desc);
        return new StructuredBuffer { Resource = buffer, Read = CreateReadView(buffer) };
    }

    private nint CreateTextureResource(Native.TextureDesc* desc)
    {
        nint device = _gpu!.Device;
        nint texture;
        Native.Check(
            ((delegate* unmanaged[Stdcall]<nint, Native.TextureDesc*, nint, nint*, int>)Native.Table(device)[5])(
                device, desc, 0, &texture),
            "CreateTexture2D");
        return texture;
    }

    // Makes a texture in place of what it held, keeping the object, so a window being resized allocates nothing.
    private void MakeTexture(ref Texture? texture, uint width, uint height, int layers, int format, bool target)
    {
        texture ??= new Texture();
        texture.Release();
        var desc = new Native.TextureDesc
        {
            Width = Math.Max(1u, width),
            Height = Math.Max(1u, height),
            MipLevels = 1,
            ArraySize = (uint)layers,
            Format = format,
            SampleCount = 1,
            Usage = Native.UsageDefault,
            Bind = Native.BindShaderResource | (target ? Native.BindRenderTarget : 0),
        };
        texture.Resource = CreateTextureResource(&desc);
        texture.Read = CreateReadView(texture.Resource);
        if (!target)
        {
            return;
        }

        const int Plain = 4;
        const int Array = 5;
        if (texture.Targets.Length != layers)
        {
            texture.Targets = new nint[layers];
        }

        for (int layer = 0; layer < layers; layer++)
        {
            var view = new Native.TargetViewDesc
            {
                Format = format,
                Dimension = layers > 1 ? Array : Plain,
                FirstSlice = (uint)layer,
                SliceCount = 1,
            };
            texture.Targets[layer] = CreateTargetView(texture.Resource, &view);
        }
    }

    private void EnsureQuadCapacity(int count) =>
        EnsureCapacity(ref _quadBuffer, ref _quadCapacity, 256, count, QuadPrimitive.SizeInBytes);

    private void EnsureTransformCapacity(int count) =>
        EnsureCapacity(ref _transformBuffer, ref _transformCapacity, 16, count, TransformPrimitive.SizeInBytes);

    private void EnsureCapacity(ref StructuredBuffer buffer, ref uint capacity, uint least, int count, int stride)
    {
        if ((uint)count <= capacity)
        {
            return;
        }

        if (capacity > 0)
        {
            QuadBufferGrowths++;
        }

        capacity = Math.Max(least, capacity);
        while (capacity < (uint)count)
        {
            capacity *= 2;
        }

        buffer.Release();
        buffer = CreateStructuredBuffer(capacity, stride);
    }

    private void EnsureSceneTexture()
    {
        uint width = _plan.Room.For(_sceneWidth, _width, MaxTextureSide);
        uint height = _plan.Room.For(_sceneHeight, _height, MaxTextureSide);
        if (_sceneTexture != null && _sceneWidth == width && _sceneHeight == height)
        {
            return;
        }

        _sceneWidth = width;
        _sceneHeight = height;
        MakeTexture(ref _sceneTexture, width, height, 1, _format, target: true);
    }

    public void ReleaseWindowSized()
    {
        if (_gpu == null)
        {
            return;
        }

        ClearState();
        _targetTexture?.Release();
        _sceneTexture?.Release();
        _sceneWidth = _sceneHeight = 0;
        ReleaseBackdropTextures();
        _backdropTexture?.Release();
        ReleaseLayerTextures();
        LayerHook.Drawing?.Released(this);
        ReleaseSwapChain();
        Flush(); // the driver keeps them until it gets to it, and nothing else will be drawn to make it
        TrimDriver();
        _needsReconfigure = true;
    }

    // The driver keeps memory of its own to draw the next frame sooner: with none coming, it lets that go too.
    private void TrimDriver()
    {
        Guid id = new(0x6007896c, 0x3244, 0x4afd, 0xbf, 0x18, 0xa6, 0xd3, 0xbe, 0xda, 0x50, 0x23); // IDXGIDevice3
        if (Marshal.QueryInterface(_gpu!.Device, in id, out nint dxgi) < 0)
        {
            return;
        }

        const int Trim = 17;
        ((delegate* unmanaged[Stdcall]<nint, void>)Native.Table(dxgi)[Trim])(dxgi);
        Native.Release(ref dxgi);
    }

    private void ReleaseDeviceResources()
    {
        if (_gpu == null)
        {
            return;
        }

        _inFrame = false;
        ClearState();
        _surfaces?.Dispose();
        _targetTexture?.Release();
        _sceneTexture?.Release();
        _sceneWidth = _sceneHeight = 0;
        ReleaseBackdrop();
        ReleaseLayers();
        _quadBuffer.Release();
        _quadCapacity = 0;
        _transformBuffer.Release();
        _transformCapacity = 0;
        _atlasTexture?.Release();
        _atlasVersion = -1;
        _atlasSource = null;
        _colorAtlasTexture?.Release();
        _colorAtlasVersion = -1;
        _colorAtlasSource = null;
        BlockTextures.Release();
        _imageAtlasTexture?.Release();
        _imageAtlasVersion = -1;
        _imageAtlasSource = null;
        Native.Release(ref _download);
        foreach (ref nint query in _frameQueries.AsSpan())
        {
            Native.Release(ref query);
        }

        Array.Clear(_frameQueued);
        Native.Release(ref _quadVertex);
        Native.Release(ref _quadPixel);
        Native.Release(ref _blend);
        Native.Release(ref _rasterizer);
        Native.Release(ref _constants);
        Native.Release(ref _nearestSampler);
        Native.Release(ref _linearSampler);
        LayerHook.Drawing?.Released(this);
        ReleaseSwapChain();
        Flush(); // a window takes one swapchain: the old one goes now, not when the driver gets to it
        // One asked for on the CPU isn't kept, so that the next renderer draws on the GPU. Where the CPU is all there
        // is (a build machine) it is kept, or each renderer would make a device and compile its shaders again.
        if (IsOffscreen && _lossReason == null && _gpuUse != AdapterUse.Software)
        {
            lock (DeviceLock)
            {
                FreeOffscreenDevices.Push(_gpu);
            }
        }
        else
        {
            _gpu.Release();
        }

        _gpu = null;
    }
}
