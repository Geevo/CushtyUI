using System.Numerics;
using System.Runtime.InteropServices;
using GpuCs.Scene;
using WebGpuSharp;
using WebGpuSharp.FFI;

namespace GpuCs.Graphics.WebGpu;

// Glass backdrops. A frame with glass is drawn in several passes: everything before a glass quad, then the region
// under it is copied out, halved and blurred (a separable Gaussian at half the size) into a layer of
// _backdrop, then drawing goes on with the glass quad sampling that layer. Glass quads share a backdrop (a
// "segment") unless something drawn since it was captured lies under them, so a row of glass buttons is one
// capture. A layer whose input is the same as last frame's is not captured or blurred again. A frame without
// glass draws exactly as before: one pass, nothing extra.
public sealed unsafe partial class WebGpuRenderer
{
    private const int BackdropLayers = 4;
    private const int MaxSegments = 32;
    private const int PassesPerSegment = 3;
    private const int MaxBlurRadius = 48; // taps each side, in half-size texels

    [StructLayout(LayoutKind.Sequential)]
    private struct BlurPass
    {
        public float InverseSourceWidth, InverseSourceHeight, DirX, DirY, Sigma, Radius, MaxU, MaxV;
    }

    private struct Segment
    {
        public int Start;                // index of its first glass quad
        public float X0, Y0, X1, Y1;     // union of its glass, logical px
        public float Sigma;              // largest blur of its glass, logical px
        public float Depth;              // largest lens depth: how far outside its glass it is read
        public int Layer;
        public bool Reused;              // the layer already holds this backdrop
    }

    private RenderPipelineHandle _blurPipeline;
    private BindGroupLayoutHandle _blurLayout;
    private SamplerHandle _sampler;
    private BufferHandle _blurPassBuffer;
    private BufferHandle _glassBuffer;
    private ulong _glassCapacity;
    private GlassPrimitive[] _glassUpload = new GlassPrimitive[4];
    private BufferHandle _liquidBuffer;
    private ulong _liquidCapacity;
    private readonly BlurPass[] _blurPasses = new BlurPass[MaxSegments * PassesPerSegment];
    private readonly Segment[] _segments = new Segment[MaxSegments];
    private bool _surfaceCopySource;

    private uint _backdropWidth, _backdropHeight;
    private TextureHandle _captureTexture, _halfTexture, _blurredXTexture, _backdropTexture;
    private TextureViewHandle _captureView, _halfView, _blurredXView, _backdropView;
    private readonly TextureViewHandle[] _backdropLayerViews = new TextureViewHandle[BackdropLayers];
    private BindGroupHandle _downsampleHalfBindGroup, _blurXBindGroup, _blurYBindGroup;
    private readonly ulong[] _layerHash = new ulong[BackdropLayers];
    private readonly bool[] _layerValid = new bool[BackdropLayers];

    /// <summary>Backdrops captured and blurred in the last frame (a reused one doesn't count).</summary>
    public int LastBackdropBlurs { get; private set; }
    /// <summary>Backdrops the last frame drew glass over, captured or reused.</summary>
    public int LastBackdropSegments { get; private set; }

    private void CreateBackdropBasics()
    {
        byte[] code = System.Text.Encoding.UTF8.GetBytes(BlurShader.Source);
        ShaderModuleHandle module;
        fixed (byte* codeBytes = code)
        {
            var wgsl = new ShaderSourceWGSLFFI
            {
                Chain = new ChainedStruct { SType = SType.ShaderSourceWGSL },
                Code = new StringViewFFI { Data = codeBytes, Length = (nuint)code.Length },
            };
            var descriptor = new ShaderModuleDescriptorFFI { NextInChain = &wgsl.Chain };
            module = WebGPU_FFI.DeviceCreateShaderModule(_device, &descriptor);
        }

        var target = new ColorTargetStateFFI { Format = TextureFormat.RGBA16Float, WriteMask = ColorWriteMask.All };
        byte* vertexEntry = stackalloc byte[]
        {
            (byte)'v', (byte)'s', (byte)'_', (byte)'m', (byte)'a', (byte)'i', (byte)'n', 0,
        };
        byte* fragmentEntry = stackalloc byte[]
        {
            (byte)'f', (byte)'s', (byte)'_', (byte)'m', (byte)'a', (byte)'i', (byte)'n', 0,
        };
        var fragment = new FragmentStateFFI
        {
            Module = module,
            EntryPoint = StringViewFFI.CreateNullTerminated(fragmentEntry),
            TargetCount = 1,
            Targets = &target,
        };
        var pipeline = new RenderPipelineDescriptorFFI
        {
            Vertex = new VertexStateFFI
            {
                Module = module,
                EntryPoint = StringViewFFI.CreateNullTerminated(vertexEntry),
            },
            Primitive = new PrimitiveState
            {
                Topology = PrimitiveTopology.TriangleList,
                FrontFace = FrontFace.CCW,
                CullMode = CullMode.None,
            },
            Multisample = new MultisampleState { Count = 1, Mask = 0xFFFFFFFF },
            Fragment = &fragment,
        };
        _blurPipeline = WebGPU_FFI.DeviceCreateRenderPipeline(_device, &pipeline);
        _blurLayout = WebGPU_FFI.RenderPipelineGetBindGroupLayout(_blurPipeline, 0);
        WebGPU_FFI.ShaderModuleRelease(module);

        var sampler = new SamplerDescriptorFFI
        {
            AddressModeU = AddressMode.ClampToEdge,
            AddressModeV = AddressMode.ClampToEdge,
            AddressModeW = AddressMode.ClampToEdge,
            MagFilter = FilterMode.Linear,
            MinFilter = FilterMode.Linear,
            MipmapFilter = MipmapFilterMode.Nearest,
            LodMinClamp = 0,
            LodMaxClamp = 32,
            MaxAnisotropy = 1,
        };
        _sampler = WebGPU_FFI.DeviceCreateSampler(_device, &sampler);
        var passes = new BufferDescriptorFFI
        {
            Usage = BufferUsage.Storage | BufferUsage.CopyDst,
            Size = (ulong)(_blurPasses.Length * sizeof(BlurPass)),
        };
        _blurPassBuffer = WebGPU_FFI.DeviceCreateBuffer(_device, &passes);
        EnsureGlassCapacity(4);
        EnsureLiquidCapacity(8);
        // Until a frame has glass the backdrop is a 1×1 placeholder, so the quad shader's bindings stay valid.
        CreateBackdropArray(1, 1);
    }

    private void EnsureGlassCapacity(int count)
    {
        if ((ulong)count <= _glassCapacity)
        {
            return;
        }

        ulong capacity = Math.Max(4, _glassCapacity);
        while (capacity < (ulong)count)
        {
            capacity *= 2;
        }

        if (_glassCapacity > 0)
        {
            QuadBufferGrowths++;
        }

        if ((nuint)_glassBuffer != 0)
        {
            WebGPU_FFI.BufferDestroy(_glassBuffer);
            _glassBuffer.Release();
            _glassBuffer = default;
        }

        _glassCapacity = capacity;
        var descriptor = new BufferDescriptorFFI
        {
            Usage = BufferUsage.Storage | BufferUsage.CopyDst,
            Size = capacity * GlassPrimitive.SizeInBytes,
        };
        _glassBuffer = WebGPU_FFI.DeviceCreateBuffer(_device, &descriptor);
        if (_glassUpload.Length < (int)capacity)
        {
            Array.Resize(ref _glassUpload, (int)capacity);
        }

        RebuildBindGroup();
    }

    private void EnsureLiquidCapacity(int count)
    {
        if ((ulong)count <= _liquidCapacity)
        {
            return;
        }

        ulong capacity = Math.Max(8, _liquidCapacity);
        while (capacity < (ulong)count)
        {
            capacity *= 2;
        }

        if (_liquidCapacity > 0)
        {
            QuadBufferGrowths++;
        }

        if ((nuint)_liquidBuffer != 0)
        {
            WebGPU_FFI.BufferDestroy(_liquidBuffer);
            _liquidBuffer.Release();
            _liquidBuffer = default;
        }

        _liquidCapacity = capacity;
        var descriptor = new BufferDescriptorFFI
        {
            Usage = BufferUsage.Storage | BufferUsage.CopyDst,
            Size = capacity * LiquidShape.SizeInBytes,
        };
        _liquidBuffer = WebGPU_FFI.DeviceCreateBuffer(_device, &descriptor);
        RebuildBindGroup();
    }

    private TextureHandle CreateTexture2D(
        uint width, uint height, uint layers, TextureFormat format, TextureUsage usage)
    {
        var descriptor = new TextureDescriptorFFI
        {
            Usage = usage,
            Dimension = TextureDimension.D2,
            Size = new Extent3D
            {
                Width = Math.Max(1, width),
                Height = Math.Max(1, height),
                DepthOrArrayLayers = layers,
            },
            Format = format,
            MipLevelCount = 1,
            SampleCount = 1,
        };
        return WebGPU_FFI.DeviceCreateTexture(_device, &descriptor);
    }

    private static TextureViewHandle CreateView(
        TextureHandle texture, TextureFormat format, TextureViewDimension dimension, uint baseLayer, uint layers)
    {
        var descriptor = new TextureViewDescriptorFFI
        {
            Format = format,
            Dimension = dimension,
            BaseMipLevel = 0,
            MipLevelCount = 1,
            BaseArrayLayer = baseLayer,
            ArrayLayerCount = layers,
            Aspect = TextureAspect.All,
        };
        return WebGPU_FFI.TextureCreateView(texture, &descriptor);
    }

    private void CreateBackdropArray(uint width, uint height)
    {
        ReleaseBackdropArray();
        _backdropTexture = CreateTexture2D(
            width,
            height,
            BackdropLayers,
            TextureFormat.RGBA16Float,
            TextureUsage.TextureBinding | TextureUsage.RenderAttachment);
        _backdropView = CreateView(
            _backdropTexture, TextureFormat.RGBA16Float, TextureViewDimension.D2Array, 0, BackdropLayers);
        for (uint i = 0; i < BackdropLayers; i++)
        {
            _backdropLayerViews[i] = CreateView(
                _backdropTexture, TextureFormat.RGBA16Float, TextureViewDimension.D2, i, 1);
        }

        for (int i = 0; i < BackdropLayers; i++)
        {
            _layerValid[i] = false;
        }
    }

    private void ReleaseBackdropArray()
    {
        for (int i = 0; i < BackdropLayers; i++)
        {
            if ((nuint)_backdropLayerViews[i] != 0)
            {
                WebGPU_FFI.TextureViewRelease(_backdropLayerViews[i]);
                _backdropLayerViews[i] = default;
            }
        }

        if ((nuint)_backdropView != 0)
        {
            WebGPU_FFI.TextureViewRelease(_backdropView);
            _backdropView = default;
        }

        if ((nuint)_backdropTexture != 0)
        {
            WebGPU_FFI.TextureDestroy(_backdropTexture);
            _backdropTexture.Release();
            _backdropTexture = default;
        }
    }

    // The backdrop is kept at half the window's size: sharp enough that a lens bends a crisp picture, where a quarter
    // gave 4 px blocks along the glass's edge.
    private static uint Half(uint size) => (size + 1) / 2;

    // A texture as big as the window is made a little bigger and kept while the window still fits it with less than
    // RoomKept to spare: dragging a window's edge made every one of them again at each step, 5 ms of a frame.
    private const uint RoomStep = 128, RoomKept = 256;

    /// <summary>
    /// The side to give a texture that must hold <paramref name="needed"/> pixels and has
    /// <paramref name="allocated"/>: what it has while that fits without too much to spare, otherwise the next
    /// multiple of 128 (no more than <paramref name="limit"/>, the device's largest side).
    /// </summary>
    internal static uint Room(uint allocated, uint needed, uint limit)
    {
        if (needed <= allocated && allocated - needed < RoomKept)
        {
            return allocated;
        }

        uint roomy = (needed + RoomStep - 1) / RoomStep * RoomStep;
        return Math.Max(needed, Math.Min(roomy, limit));
    }

    /// <summary>Makes the backdrop textures for the current size (first glass frame, then after a resize).</summary>
    private void EnsureBackdropTextures()
    {
        uint width = Room(_backdropWidth, _width, _maxTextureSide);
        uint height = Room(_backdropHeight, _height, _maxTextureSide);
        if (_backdropWidth == width && _backdropHeight == height && (nuint)_captureTexture != 0)
        {
            return;
        }

        ReleaseBackdropTextures();
        _backdropWidth = width;
        _backdropHeight = height;
        _captureTexture = CreateTexture2D(
            width, height, 1, _format, TextureUsage.TextureBinding | TextureUsage.CopyDst);
        _captureView = WebGPU_FFI.TextureCreateView(_captureTexture, null);
        const TextureUsage ScratchUsage = TextureUsage.TextureBinding | TextureUsage.RenderAttachment;
        _halfTexture = CreateTexture2D(Half(width), Half(height), 1, TextureFormat.RGBA16Float, ScratchUsage);
        _halfView = WebGPU_FFI.TextureCreateView(_halfTexture, null);
        _blurredXTexture = CreateTexture2D(
            Half(width), Half(height), 1, TextureFormat.RGBA16Float, ScratchUsage);
        _blurredXView = WebGPU_FFI.TextureCreateView(_blurredXTexture, null);
        CreateBackdropArray(Half(width), Half(height));
        _downsampleHalfBindGroup = BlurBindGroup(_captureView);
        _blurXBindGroup = BlurBindGroup(_halfView);
        _blurYBindGroup = BlurBindGroup(_blurredXView);
        RebuildBindGroup();
    }

    private BindGroupHandle BlurBindGroup(TextureViewHandle source)
    {
        BindGroupEntryFFI* entries = stackalloc BindGroupEntryFFI[3];
        entries[0] = new BindGroupEntryFFI { Binding = 0, TextureView = source };
        entries[1] = new BindGroupEntryFFI { Binding = 1, Sampler = _sampler };
        entries[2] = new BindGroupEntryFFI
        {
            Binding = 2,
            Buffer = _blurPassBuffer,
            Size = (ulong)(_blurPasses.Length * sizeof(BlurPass)),
        };
        var descriptor = new BindGroupDescriptorFFI { Layout = _blurLayout, EntryCount = 3, Entries = entries };
        return WebGPU_FFI.DeviceCreateBindGroup(_device, &descriptor);
    }

    private static void Release(ref BindGroupHandle handle)
    {
        if ((nuint)handle != 0)
        {
            handle.Release();
            handle = default;
        }
    }

    private static void Release(ref TextureHandle texture, ref TextureViewHandle view)
    {
        if ((nuint)view != 0)
        {
            WebGPU_FFI.TextureViewRelease(view);
            view = default;
        }

        if ((nuint)texture != 0)
        {
            WebGPU_FFI.TextureDestroy(texture);
            texture.Release();
            texture = default;
        }
    }

    private void ReleaseBackdropTextures()
    {
        Release(ref _downsampleHalfBindGroup);
        Release(ref _blurXBindGroup);
        Release(ref _blurYBindGroup);
        Release(ref _captureTexture, ref _captureView);
        Release(ref _halfTexture, ref _halfView);
        Release(ref _blurredXTexture, ref _blurredXView);
        _backdropWidth = _backdropHeight = 0;
    }

    private void ReleaseBackdrop()
    {
        ReleaseBackdropTextures();
        ReleaseBackdropArray();
        if ((nuint)_glassBuffer != 0)
        {
            WebGPU_FFI.BufferDestroy(_glassBuffer);
            _glassBuffer.Release();
            _glassBuffer = default;
        }

        _glassCapacity = 0;
        if ((nuint)_liquidBuffer != 0)
        {
            WebGPU_FFI.BufferDestroy(_liquidBuffer);
            _liquidBuffer.Release();
            _liquidBuffer = default;
        }

        _liquidCapacity = 0;
        if ((nuint)_blurPassBuffer != 0)
        {
            WebGPU_FFI.BufferDestroy(_blurPassBuffer);
            _blurPassBuffer.Release();
            _blurPassBuffer = default;
        }

        if ((nuint)_sampler != 0)
        {
            WebGPU_FFI.SamplerRelease(_sampler);
            _sampler = default;
        }

        if ((nuint)_blurLayout != 0)
        {
            WebGPU_FFI.BindGroupLayoutRelease(_blurLayout);
            _blurLayout = default;
        }

        if ((nuint)_blurPipeline != 0)
        {
            _blurPipeline.Release();
            _blurPipeline = default;
        }
    }

    // ---- Planning ---------------------------------------------------------------------------

    /// <summary>
    /// The window rect (logical px) a quad can draw in: its bounds grown by <paramref name="pad"/> (a shadow's reach
    /// instead for shadows), clipped.
    /// </summary>
    private static bool ScreenRect(
        in QuadPrimitive quad, ReadOnlySpan<TransformPrimitive> transforms, float pad, out float x0, out float y0,
        out float x1, out float y1)
    {
        float reach = quad.Kind == QuadPrimitive.KindShadow ? (3 * quad.BorderWidth) + 1 : pad;
        x0 = MathF.Max(quad.Bounds.X - reach, quad.Clip.X);
        y0 = MathF.Max(quad.Bounds.Y - reach, quad.Clip.Y);
        x1 = MathF.Min(quad.Bounds.X + quad.Bounds.Z + reach, quad.Clip.X + quad.Clip.Z);
        y1 = MathF.Min(quad.Bounds.Y + quad.Bounds.W + reach, quad.Clip.Y + quad.Clip.W);
        int transformIndex = (int)quad.Transform;
        if (transformIndex != 0 && transformIndex < transforms.Length)
        {
            ref readonly TransformPrimitive transform = ref transforms[transformIndex];
            Vector2 topLeft = Map(transform, x0, y0);
            Vector2 topRight = Map(transform, x1, y0);
            Vector2 bottomLeft = Map(transform, x0, y1);
            Vector2 bottomRight = Map(transform, x1, y1);
            Vector2 min = Vector2.Min(Vector2.Min(topLeft, topRight), Vector2.Min(bottomLeft, bottomRight));
            Vector2 max = Vector2.Max(Vector2.Max(topLeft, topRight), Vector2.Max(bottomLeft, bottomRight));
            x0 = MathF.Max(min.X, transform.ScreenClip.X);
            y0 = MathF.Max(min.Y, transform.ScreenClip.Y);
            x1 = MathF.Min(max.X, transform.ScreenClip.X + transform.ScreenClip.Z);
            y1 = MathF.Min(max.Y, transform.ScreenClip.Y + transform.ScreenClip.W);
        }

        return x1 > x0 && y1 > y0;
    }

    private static Vector2 Map(in TransformPrimitive transform, float x, float y) =>
        new(
            (x * transform.Linear.X) + (y * transform.Linear.Z) + transform.Translation.X,
            (x * transform.Linear.Y) + (y * transform.Linear.W) + transform.Translation.Y);

    /// <summary>Whether quad <paramref name="q"/> draws anything inside the window rect (x0, y0)-(x1, y1).</summary>
    // A shadow whose hole is exactly the next quad, a glass: that glass's own shadow.
    private static bool CastByGlass(
        ReadOnlySpan<QuadPrimitive> quads, ReadOnlySpan<TransformPrimitive> transforms, int shadowIndex)
    {
        ref readonly QuadPrimitive shadow = ref quads[shadowIndex];
        if (shadow.Kind != QuadPrimitive.KindShadow || shadow.Transform != 0 || shadowIndex + 1 >= quads.Length)
        {
            return false;
        }

        ref readonly QuadPrimitive glass = ref quads[shadowIndex + 1];
        if (!glass.IsGlass)
        {
            return false;
        }

        if (!ScreenRect(glass, transforms, 0, out float x0, out float y0, out float x1, out float y1))
        {
            return false;
        }

        return HoleIs(shadow, x0, y0, x1, y1);
    }

    private static bool HoleIs(in QuadPrimitive shadow, float x0, float y0, float x1, float y1)
    {
        float spread = shadow.BorderColor.Z;
        float holeX0 = shadow.Bounds.X + spread - shadow.BorderColor.X;
        float holeY0 = shadow.Bounds.Y + spread - shadow.BorderColor.Y;
        float holeX1 = shadow.Bounds.X + shadow.Bounds.Z - spread - shadow.BorderColor.X;
        float holeY1 = shadow.Bounds.Y + shadow.Bounds.W - spread - shadow.BorderColor.Y;
        const float Tolerance = 0.01f;
        return MathF.Abs(holeX0 - x0) < Tolerance
            && MathF.Abs(holeY0 - y0) < Tolerance
            && MathF.Abs(holeX1 - x1) < Tolerance
            && MathF.Abs(holeY1 - y1) < Tolerance;
    }

    private static bool DrawsInside(
        in QuadPrimitive quad, ReadOnlySpan<TransformPrimitive> transforms, float x0, float y0, float x1, float y1)
    {
        if (!ScreenRect(quad, transforms, 1, out float quadX0, out float quadY0, out float quadX1, out float quadY1))
        {
            return false;
        }

        if (quadX1 <= x0 || quadX0 >= x1 || quadY1 <= y0 || quadY0 >= y1)
        {
            return false;
        }

        if (quad.Kind == QuadPrimitive.KindShadow && quad.Transform == 0)
        {
            // A shadow isn't drawn under the box that casts it: when that box covers the rect, it draws nothing there.
            float spread = quad.BorderColor.Z;
            float holeX0 = quad.Bounds.X + spread - quad.BorderColor.X;
            float holeY0 = quad.Bounds.Y + spread - quad.BorderColor.Y;
            float holeX1 = quad.Bounds.X + quad.Bounds.Z - spread - quad.BorderColor.X;
            float holeY1 = quad.Bounds.Y + quad.Bounds.W - spread - quad.BorderColor.Y;
            // The common case is the glass's own shadow, whose hole is exactly the glass's box, rounded the same.
            if (HoleIs(quad, x0, y0, x1, y1))
            {
                return false;
            }

            // how far the hole's corners round inward
            float cornerInset = MathF.Max(0, quad.CornerRadii.X - spread) * 0.2929f;
            bool holeCoversRect = holeX0 + cornerInset <= x0 && holeY0 + cornerInset <= y0
                && holeX1 - cornerInset >= x1 && holeY1 - cornerInset >= y1;
            if (holeCoversRect)
            {
                return false;
            }
        }

        return true;
    }

    // How far outside its box glass reads: the lens and its colour split, and the surface's bumps.
    private static float ReachOf(in GlassPrimitive glass) => (glass.Lens.Y * (1 + glass.Lens.W)) + glass.Surface.Y;

    /// <summary>
    /// Splits the frame at glass: fills <see cref="_segments"/> and each glass's backdrop layer in
    /// <see cref="_glassUpload"/>. Returns the number of segments.
    /// </summary>
    private int PlanBackdrops(
        ReadOnlySpan<QuadPrimitive> quads, ReadOnlySpan<TransformPrimitive> transforms,
        ReadOnlySpan<GlassPrimitive> glasses)
    {
        int count = 0;
        int since = 0; // first quad drawn after the current segment's capture
        for (int quadIndex = 0; quadIndex < quads.Length; quadIndex++)
        {
            ref readonly QuadPrimitive quad = ref quads[quadIndex];
            if (!quad.IsGlass)
            {
                continue;
            }

            int glassIndex = (int)quad.Glass;
            if ((uint)glassIndex >= (uint)glasses.Length)
            {
                continue;
            }

            if (!ScreenRect(quad, transforms, 0, out float x0, out float y0, out float x1, out float y1))
            {
                _glassUpload[glassIndex].Look.Z = -1;
                continue;
            }

            bool join = count > 0;
            if (join)
            {
                for (int j = since; j < quadIndex && join; j++)
                {
                    if (DrawsInside(quads[j], transforms, x0, y0, x1, y1))
                    {
                        // Glass sharing a backdrop doesn't see the other glass's shadows, so a row of glass
                        // pills is one capture, not one each.
                        if (CastByGlass(quads, transforms, j))
                        {
                            continue;
                        }

                        join = false;
                    }
                }
            }

            if (!join && count < MaxSegments)
            {
                ref Segment segment = ref _segments[count];
                segment.Start = quadIndex;
                segment.X0 = x0;
                segment.Y0 = y0;
                segment.X1 = x1;
                segment.Y1 = y1;
                segment.Sigma = glasses[glassIndex].Lens.X;
                // the colour split reads further out
                segment.Depth = ReachOf(glasses[glassIndex]);
                segment.Layer = Math.Min(count, BackdropLayers - 1);
                segment.Reused = false;
                count++;
                since = quadIndex;
            }
            else
            {
                ref Segment segment = ref _segments[count - 1];
                segment.X0 = MathF.Min(segment.X0, x0);
                segment.Y0 = MathF.Min(segment.Y0, y0);
                segment.X1 = MathF.Max(segment.X1, x1);
                segment.Y1 = MathF.Max(segment.Y1, y1);
                segment.Sigma = MathF.Max(segment.Sigma, glasses[glassIndex].Lens.X);
                segment.Depth = MathF.Max(segment.Depth, ReachOf(glasses[glassIndex]));
            }

            _glassUpload[glassIndex].Look.Z = _segments[count - 1].Layer;
        }

        return count;
    }

    // ---- Regions ----------------------------------------------------------------------------

    private struct Regions
    {
        // Half-size texels written by the last blur (under the glass).
        public int WrittenX0, WrittenY0, WrittenX1, WrittenY1;

        // Half-size texels the passes read (the blur's reach around it).
        public int ReadX0, ReadY0, ReadX1, ReadY1;
        public float BlurSigma;
        public int Radius;
    }

    private Regions RegionsOf(in Segment segment, float scale)
    {
        int texelsWide = (int)Half(_width), texelsHigh = (int)Half(_height);
        Regions regions;
        regions.BlurSigma = MathF.Max(0.75f, segment.Sigma * scale / 2);
        regions.Radius = Math.Min(MaxBlurRadius, (int)MathF.Ceiling(3 * regions.BlurSigma));
        if ((regions.Radius & 1) != 0)
        {
            regions.Radius++; // taps go in pairs
        }

        // The lens reads up to its depth outside the glass.
        float pad = (MathF.Max(0, segment.Depth) * scale / 2) + 1;
        regions.WrittenX0 = Math.Clamp((int)MathF.Floor((((segment.X0 * scale) + Origin) / 2) - pad), 0, texelsWide);
        regions.WrittenY0 = Math.Clamp((int)MathF.Floor((((segment.Y0 * scale) + Origin) / 2) - pad), 0, texelsHigh);
        regions.WrittenX1 = Math.Clamp(
            (int)MathF.Ceiling((((segment.X1 * scale) + Origin) / 2) + pad), 0, texelsWide);
        regions.WrittenY1 = Math.Clamp(
            (int)MathF.Ceiling((((segment.Y1 * scale) + Origin) / 2) + pad), 0, texelsHigh);
        int margin = regions.Radius + 1;
        regions.ReadX0 = Math.Max(0, regions.WrittenX0 - margin);
        regions.ReadY0 = Math.Max(0, regions.WrittenY0 - margin);
        regions.ReadX1 = Math.Min(texelsWide, regions.WrittenX1 + margin);
        regions.ReadY1 = Math.Min(texelsHigh, regions.WrittenY1 + margin);
        return regions;
    }

    private static ulong Mix(ulong hash, ulong value)
    {
        hash ^= value * 0x9E3779B97F4A7C15UL;
        return BitOperations.RotateLeft(hash, 27) * 0x94D049BB133111EBUL;
    }

    private static ulong Mix(ulong hash, ReadOnlySpan<byte> bytes)
    {
        ReadOnlySpan<ulong> words = MemoryMarshal.Cast<byte, ulong>(bytes);
        for (int i = 0; i < words.Length; i++)
        {
            hash = Mix(hash, words[i]);
        }

        return hash;
    }

    /// <summary>
    /// A hash of everything that decides a backdrop: the quads drawn before it within its reach, and its region.
    /// </summary>
    private ulong BackdropHash(
        ReadOnlySpan<QuadPrimitive> quads, ReadOnlySpan<TransformPrimitive> transforms,
        ReadOnlySpan<LiquidShape> liquids, in Segment segment, in Regions regions, float scale, ColorF clear)
    {
        float x0 = ((regions.ReadX0 * 2) - Origin) / scale;
        float y0 = ((regions.ReadY0 * 2) - Origin) / scale;
        float x1 = ((regions.ReadX1 * 2) - Origin) / scale;
        float y1 = ((regions.ReadY1 * 2) - Origin) / scale;
        ulong hash = Mix(0xCBF29CE484222325UL, ((ulong)(uint)regions.WrittenX0 << 32) | (uint)regions.WrittenY0);
        hash = Mix(hash, ((ulong)(uint)regions.WrittenX1 << 32) | (uint)regions.WrittenY1);
        ulong readRegion = ((ulong)(uint)regions.ReadX0 << 48) ^ ((ulong)(uint)regions.ReadY0 << 32)
            ^ ((ulong)(uint)regions.ReadX1 << 16) ^ (uint)regions.ReadY1;
        hash = Mix(hash, readRegion);
        ulong sigmaBits = BitConverter.SingleToUInt32Bits(regions.BlurSigma);
        hash = Mix(hash, (sigmaBits << 32) | BitConverter.SingleToUInt32Bits(scale));
        hash = Mix(
            hash, ((ulong)BitConverter.SingleToUInt32Bits(clear.R) << 32) | BitConverter.SingleToUInt32Bits(clear.G));
        hash = Mix(
            hash, ((ulong)BitConverter.SingleToUInt32Bits(clear.B) << 32) | BitConverter.SingleToUInt32Bits(clear.A));
        hash = Mix(
            hash,
            ((ulong)(uint)_atlasVersion << 40) ^ ((ulong)(uint)_colorAtlasVersion << 20) ^ (uint)_imageAtlasVersion);
        for (int j = 0; j < segment.Start; j++)
        {
            ref readonly QuadPrimitive quad = ref quads[j];
            bool onScreen = ScreenRect(
                quad, transforms, 1, out float quadX0, out float quadY0, out float quadX1, out float quadY1);
            if (!onScreen)
            {
                continue;
            }

            if (quadX1 <= x0 || quadX0 >= x1 || quadY1 <= y0 || quadY0 >= y1)
            {
                continue;
            }

            hash = Mix(hash, (ulong)j);
            hash = Mix(hash, MemoryMarshal.AsBytes(new ReadOnlySpan<QuadPrimitive>(in quad)));
            int transformIndex = (int)quad.Transform;
            if (transformIndex != 0 && transformIndex < transforms.Length)
            {
                hash = Mix(hash, MemoryMarshal.AsBytes(transforms.Slice(transformIndex, 1)));
            }

            if (quad.Kind == QuadPrimitive.KindLiquid)
            {
                int start = (int)quad.LiquidStart, count = (int)quad.LiquidCount;
                if (start >= 0 && count > 0 && start + count <= liquids.Length)
                {
                    hash = Mix(hash, MemoryMarshal.AsBytes(liquids.Slice(start, count)));
                }
            }
        }

        return hash;
    }

    // ---- Encoding ---------------------------------------------------------------------------

    // The source texture has sourceWidth by sourceHeight texels, of which the window's are usedWidth by usedHeight:
    // a read past those stops at the last of them, as it did at the edge of a texture of the window's own size.
    private void SetBlurPass(
        int index, uint sourceWidth, uint sourceHeight, uint usedWidth, uint usedHeight, float dirX, float dirY,
        float sigma, int radius)
    {
        ref BlurPass pass = ref _blurPasses[index];
        pass.InverseSourceWidth = 1f / sourceWidth;
        pass.InverseSourceHeight = 1f / sourceHeight;
        pass.MaxU = (usedWidth - 0.5f) / sourceWidth;
        pass.MaxV = (usedHeight - 0.5f) / sourceHeight;
        pass.DirX = dirX;
        pass.DirY = dirY;
        pass.Sigma = sigma;
        pass.Radius = radius;
    }

    /// <summary>
    /// Fills the blur parameters of segment <paramref name="segmentIndex"/> (three passes from index 4k).
    /// </summary>
    private void PrepareBlur(int segmentIndex, in Regions regions)
    {
        int firstPass = segmentIndex * PassesPerSegment;
        uint halfWidth = Half(_backdropWidth), halfHeight = Half(_backdropHeight);
        uint usedWidth = Half(_width), usedHeight = Half(_height);
        SetBlurPass(firstPass + 0, _backdropWidth, _backdropHeight, _width, _height, 0, 0, 0, 0);
        SetBlurPass(
            firstPass + 1, halfWidth, halfHeight, usedWidth, usedHeight, 1, 0, regions.BlurSigma, regions.Radius);
        SetBlurPass(
            firstPass + 2, halfWidth, halfHeight, usedWidth, usedHeight, 0, 1, regions.BlurSigma, regions.Radius);
    }

    private void BlurPassDraw(
        CommandEncoderHandle encoder, TextureViewHandle target, BindGroupHandle source, int pass, int x0, int y0,
        int x1, int y1)
    {
        if (x1 <= x0 || y1 <= y0)
        {
            return;
        }

        var color = new RenderPassColorAttachmentFFI
        {
            View = target,
            LoadOp = LoadOp.Load,
            StoreOp = StoreOp.Store,
            DepthSlice = uint.MaxValue,
        };
        var descriptor = new RenderPassDescriptorFFI { ColorAttachmentCount = 1, ColorAttachments = &color };
        RenderPassEncoderHandle renderPass = WebGPU_FFI.CommandEncoderBeginRenderPass(encoder, &descriptor);
        WebGPU_FFI.RenderPassEncoderSetPipeline(renderPass, _blurPipeline);
        WebGPU_FFI.RenderPassEncoderSetBindGroup(renderPass, 0, source, 0, null);
        WebGPU_FFI.RenderPassEncoderSetScissorRect(renderPass, (uint)x0, (uint)y0, (uint)(x1 - x0), (uint)(y1 - y0));
        WebGPU_FFI.RenderPassEncoderDraw(renderPass, 3, 1, 0, (uint)pass);
        WebGPU_FFI.RenderPassEncoderEnd(renderPass);
        WebGPU_FFI.RenderPassEncoderRelease(renderPass);
    }

    /// <summary>
    /// Copies the region under segment <paramref name="segmentIndex"/> out of the frame and blurs it into its layer.
    /// </summary>
    private void EncodeBackdrop(CommandEncoderHandle encoder, int segmentIndex, in Regions regions)
    {
        ref Segment segment = ref _segments[segmentIndex];
        uint copyX0 = (uint)(regions.ReadX0 * 2), copyY0 = (uint)(regions.ReadY0 * 2);
        uint copyX1 = Math.Min(_width, (uint)(regions.ReadX1 * 2)), copyY1 = Math.Min(
            _height, (uint)(regions.ReadY1 * 2));
        if (copyX1 <= copyX0 || copyY1 <= copyY0)
        {
            return;
        }

        var source = new TexelCopyTextureInfoFFI
        {
            Texture = _frameTexture,
            MipLevel = 0,
            Origin = new Origin3D { X = copyX0, Y = copyY0, Z = 0 },
            Aspect = TextureAspect.All,
        };
        var destination = new TexelCopyTextureInfoFFI
        {
            Texture = _captureTexture,
            MipLevel = 0,
            Origin = new Origin3D { X = copyX0, Y = copyY0, Z = 0 },
            Aspect = TextureAspect.All,
        };
        var extent = new Extent3D { Width = copyX1 - copyX0, Height = copyY1 - copyY0, DepthOrArrayLayers = 1 };
        WebGPU_FFI.CommandEncoderCopyTextureToTexture(encoder, &source, &destination, &extent);
        int firstPass = segmentIndex * PassesPerSegment;
        BlurPassDraw(
            encoder,
            _halfView,
            _downsampleHalfBindGroup,
            firstPass + 0,
            regions.ReadX0,
            regions.ReadY0,
            regions.ReadX1,
            regions.ReadY1);
        BlurPassDraw(
            encoder,
            _blurredXView,
            _blurXBindGroup,
            firstPass + 1,
            regions.WrittenX0,
            regions.ReadY0,
            regions.WrittenX1,
            regions.ReadY1);
        BlurPassDraw(
            encoder,
            _backdropLayerViews[segment.Layer],
            _blurYBindGroup,
            firstPass + 2,
            regions.WrittenX0,
            regions.WrittenY0,
            regions.WrittenX1,
            regions.WrittenY1);
    }
}
