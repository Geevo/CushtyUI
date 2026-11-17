using System.Numerics;
using System.Runtime.InteropServices;
using GpuCs.Scene;
using WebGpuSharp;
using WebGpuSharp.FFI;

namespace GpuCs.Graphics.WebGpu;

// Glass backdrops. A frame with glass is drawn in several passes: everything before a glass quad, then the region
// under it is copied out, halved twice and blurred (a separable Gaussian at a quarter of the size) into a layer of
// _backdrop, then drawing goes on with the glass quad sampling that layer. Glass quads share a backdrop (a
// "segment") unless something drawn since it was captured lies under them, so a row of glass buttons is one
// capture. A layer whose input is the same as last frame's is not captured or blurred again. A frame without
// glass draws exactly as before: one pass, nothing extra.
public sealed unsafe partial class WebGpuRenderer
{
    private const int BackdropLayers = 4;
    private const int MaxSegments = 32;
    private const int PassesPerSegment = 4;
    private const int MaxBlurRadius = 48; // taps each side, in quarter-size texels

    [StructLayout(LayoutKind.Sequential)]
    private struct BlurPass { public float InvSrcW, InvSrcH, DirX, DirY, Sigma, Radius, Pad0, Pad1; }

    private struct Segment
    {
        public int Start;                // index of its first glass quad
        public float X0, Y0, X1, Y1;     // union of its glass, logical px
        public float Sigma;              // largest blur of its glass, logical px
        public float Depth;              // largest lens depth: how far outside its glass it is read
        public int Layer;
        public bool Reused;              // the layer already holds this backdrop
    }

    private RenderPipelineHandle _blurPipelineH;
    private BindGroupLayoutHandle _blurLayoutH;
    private SamplerHandle _samplerH;
    private BufferHandle _blurPassH;
    private BufferHandle _glassH;
    private ulong _glassCapacity;
    private GlassPrimitive[] _glassUpload = new GlassPrimitive[4];
    private BufferHandle _liquidH;
    private ulong _liquidCapacity;
    private readonly BlurPass[] _blurPasses = new BlurPass[MaxSegments * PassesPerSegment];
    private readonly Segment[] _segments = new Segment[MaxSegments];
    private bool _surfaceCopySrc;

    private uint _backdropW, _backdropH;
    private TextureHandle _captureH, _halfH, _quarterAH, _quarterBH, _backdropTexH;
    private TextureViewHandle _captureViewH, _halfViewH, _quarterAViewH, _quarterBViewH, _backdropViewH;
    private readonly TextureViewHandle[] _layerViewH = new TextureViewHandle[BackdropLayers];
    private BindGroupHandle _bgDown1H, _bgDown2H, _bgBlurXH, _bgBlurYH;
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
        fixed (byte* c = code)
        {
            var wgsl = new ShaderSourceWGSLFFI { Chain = new ChainedStruct { SType = SType.ShaderSourceWGSL }, Code = new StringViewFFI { Data = c, Length = (nuint)code.Length } };
            var desc = new ShaderModuleDescriptorFFI { NextInChain = &wgsl.Chain };
            module = WebGPU_FFI.DeviceCreateShaderModule(_deviceH, &desc);
        }
        var target = new ColorTargetStateFFI { Format = TextureFormat.RGBA16Float, WriteMask = ColorWriteMask.All };
        byte* vsMain = stackalloc byte[] { (byte)'v', (byte)'s', (byte)'_', (byte)'m', (byte)'a', (byte)'i', (byte)'n', 0 };
        byte* fsMain = stackalloc byte[] { (byte)'f', (byte)'s', (byte)'_', (byte)'m', (byte)'a', (byte)'i', (byte)'n', 0 };
        var fragment = new FragmentStateFFI { Module = module, EntryPoint = StringViewFFI.CreateNullTerminated(fsMain), TargetCount = 1, Targets = &target };
        var pipeline = new RenderPipelineDescriptorFFI
        {
            Vertex = new VertexStateFFI { Module = module, EntryPoint = StringViewFFI.CreateNullTerminated(vsMain) },
            Primitive = new PrimitiveState { Topology = PrimitiveTopology.TriangleList, FrontFace = FrontFace.CCW, CullMode = CullMode.None },
            Multisample = new MultisampleState { Count = 1, Mask = 0xFFFFFFFF },
            Fragment = &fragment,
        };
        _blurPipelineH = WebGPU_FFI.DeviceCreateRenderPipeline(_deviceH, &pipeline);
        _blurLayoutH = WebGPU_FFI.RenderPipelineGetBindGroupLayout(_blurPipelineH, 0);
        WebGPU_FFI.ShaderModuleRelease(module);

        var sampler = new SamplerDescriptorFFI
        {
            AddressModeU = AddressMode.ClampToEdge, AddressModeV = AddressMode.ClampToEdge, AddressModeW = AddressMode.ClampToEdge,
            MagFilter = FilterMode.Linear, MinFilter = FilterMode.Linear, MipmapFilter = MipmapFilterMode.Nearest,
            LodMinClamp = 0, LodMaxClamp = 32, MaxAnisotropy = 1,
        };
        _samplerH = WebGPU_FFI.DeviceCreateSampler(_deviceH, &sampler);
        var passes = new BufferDescriptorFFI { Usage = BufferUsage.Storage | BufferUsage.CopyDst, Size = (ulong)(_blurPasses.Length * sizeof(BlurPass)) };
        _blurPassH = WebGPU_FFI.DeviceCreateBuffer(_deviceH, &passes);
        EnsureGlassCapacity(4);
        EnsureLiquidCapacity(8);
        // Until a frame has glass the backdrop is a 1×1 placeholder, so the quad shader's bindings stay valid.
        CreateBackdropArray(1, 1);
    }

    private void EnsureGlassCapacity(int count)
    {
        if ((ulong)count <= _glassCapacity) return;
        ulong capacity = Math.Max(4, _glassCapacity);
        while (capacity < (ulong)count) capacity *= 2;
        if (_glassCapacity > 0) QuadBufferGrowths++;
        if ((nuint)_glassH != 0) { WebGPU_FFI.BufferDestroy(_glassH); _glassH.Release(); _glassH = default; }
        _glassCapacity = capacity;
        var desc = new BufferDescriptorFFI { Usage = BufferUsage.Storage | BufferUsage.CopyDst, Size = capacity * GlassPrimitive.SizeInBytes };
        _glassH = WebGPU_FFI.DeviceCreateBuffer(_deviceH, &desc);
        if (_glassUpload.Length < (int)capacity) Array.Resize(ref _glassUpload, (int)capacity);
        RebuildBindGroup();
    }

    private void EnsureLiquidCapacity(int count)
    {
        if ((ulong)count <= _liquidCapacity) return;
        ulong capacity = Math.Max(8, _liquidCapacity);
        while (capacity < (ulong)count) capacity *= 2;
        if (_liquidCapacity > 0) QuadBufferGrowths++;
        if ((nuint)_liquidH != 0) { WebGPU_FFI.BufferDestroy(_liquidH); _liquidH.Release(); _liquidH = default; }
        _liquidCapacity = capacity;
        var desc = new BufferDescriptorFFI { Usage = BufferUsage.Storage | BufferUsage.CopyDst, Size = capacity * LiquidShape.SizeInBytes };
        _liquidH = WebGPU_FFI.DeviceCreateBuffer(_deviceH, &desc);
        RebuildBindGroup();
    }

    private TextureHandle CreateTexture2D(uint w, uint h, uint layers, TextureFormat format, TextureUsage usage)
    {
        var desc = new TextureDescriptorFFI
        {
            Usage = usage,
            Dimension = TextureDimension.D2,
            Size = new Extent3D { Width = Math.Max(1, w), Height = Math.Max(1, h), DepthOrArrayLayers = layers },
            Format = format,
            MipLevelCount = 1,
            SampleCount = 1,
        };
        return WebGPU_FFI.DeviceCreateTexture(_deviceH, &desc);
    }

    private static TextureViewHandle CreateView(TextureHandle texture, TextureFormat format, TextureViewDimension dimension, uint baseLayer, uint layers)
    {
        var desc = new TextureViewDescriptorFFI
        {
            Format = format,
            Dimension = dimension,
            BaseMipLevel = 0,
            MipLevelCount = 1,
            BaseArrayLayer = baseLayer,
            ArrayLayerCount = layers,
            Aspect = TextureAspect.All,
        };
        return WebGPU_FFI.TextureCreateView(texture, &desc);
    }

    private void CreateBackdropArray(uint w, uint h)
    {
        ReleaseBackdropArray();
        _backdropTexH = CreateTexture2D(w, h, BackdropLayers, TextureFormat.RGBA16Float, TextureUsage.TextureBinding | TextureUsage.RenderAttachment);
        _backdropViewH = CreateView(_backdropTexH, TextureFormat.RGBA16Float, TextureViewDimension.D2Array, 0, BackdropLayers);
        for (uint i = 0; i < BackdropLayers; i++)
            _layerViewH[i] = CreateView(_backdropTexH, TextureFormat.RGBA16Float, TextureViewDimension.D2, i, 1);
        for (int i = 0; i < BackdropLayers; i++) _layerValid[i] = false;
    }

    private void ReleaseBackdropArray()
    {
        for (int i = 0; i < BackdropLayers; i++)
            if ((nuint)_layerViewH[i] != 0) { WebGPU_FFI.TextureViewRelease(_layerViewH[i]); _layerViewH[i] = default; }
        if ((nuint)_backdropViewH != 0) { WebGPU_FFI.TextureViewRelease(_backdropViewH); _backdropViewH = default; }
        if ((nuint)_backdropTexH != 0) { WebGPU_FFI.TextureDestroy(_backdropTexH); _backdropTexH.Release(); _backdropTexH = default; }
    }

    private static uint Quarter(uint n) => (n + 3) / 4;
    private static uint Half(uint n) => (n + 1) / 2;

    /// <summary>Makes the backdrop textures for the current size (first glass frame, then after a resize).</summary>
    private void EnsureBackdropTextures()
    {
        if (_backdropW == _width && _backdropH == _height && (nuint)_captureH != 0) return;
        ReleaseBackdropTextures();
        _backdropW = _width;
        _backdropH = _height;
        _captureH = CreateTexture2D(_width, _height, 1, _format, TextureUsage.TextureBinding | TextureUsage.CopyDst);
        _captureViewH = WebGPU_FFI.TextureCreateView(_captureH, null);
        const TextureUsage scratch = TextureUsage.TextureBinding | TextureUsage.RenderAttachment;
        _halfH = CreateTexture2D(Half(_width), Half(_height), 1, TextureFormat.RGBA16Float, scratch);
        _halfViewH = WebGPU_FFI.TextureCreateView(_halfH, null);
        _quarterAH = CreateTexture2D(Quarter(_width), Quarter(_height), 1, TextureFormat.RGBA16Float, scratch);
        _quarterAViewH = WebGPU_FFI.TextureCreateView(_quarterAH, null);
        _quarterBH = CreateTexture2D(Quarter(_width), Quarter(_height), 1, TextureFormat.RGBA16Float, scratch);
        _quarterBViewH = WebGPU_FFI.TextureCreateView(_quarterBH, null);
        CreateBackdropArray(Quarter(_width), Quarter(_height));
        _bgDown1H = BlurBindGroup(_captureViewH);
        _bgDown2H = BlurBindGroup(_halfViewH);
        _bgBlurXH = BlurBindGroup(_quarterAViewH);
        _bgBlurYH = BlurBindGroup(_quarterBViewH);
        RebuildBindGroup();
    }

    private BindGroupHandle BlurBindGroup(TextureViewHandle source)
    {
        BindGroupEntryFFI* entries = stackalloc BindGroupEntryFFI[3];
        entries[0] = new BindGroupEntryFFI { Binding = 0, TextureView = source };
        entries[1] = new BindGroupEntryFFI { Binding = 1, Sampler = _samplerH };
        entries[2] = new BindGroupEntryFFI { Binding = 2, Buffer = _blurPassH, Size = (ulong)(_blurPasses.Length * sizeof(BlurPass)) };
        var desc = new BindGroupDescriptorFFI { Layout = _blurLayoutH, EntryCount = 3, Entries = entries };
        return WebGPU_FFI.DeviceCreateBindGroup(_deviceH, &desc);
    }

    private static void Release(ref BindGroupHandle h)
    {
        if ((nuint)h != 0) { h.Release(); h = default; }
    }

    private static void Release(ref TextureHandle t, ref TextureViewHandle v)
    {
        if ((nuint)v != 0) { WebGPU_FFI.TextureViewRelease(v); v = default; }
        if ((nuint)t != 0) { WebGPU_FFI.TextureDestroy(t); t.Release(); t = default; }
    }

    private void ReleaseBackdropTextures()
    {
        Release(ref _bgDown1H);
        Release(ref _bgDown2H);
        Release(ref _bgBlurXH);
        Release(ref _bgBlurYH);
        Release(ref _captureH, ref _captureViewH);
        Release(ref _halfH, ref _halfViewH);
        Release(ref _quarterAH, ref _quarterAViewH);
        Release(ref _quarterBH, ref _quarterBViewH);
        _backdropW = _backdropH = 0;
    }

    private void ReleaseBackdrop()
    {
        ReleaseBackdropTextures();
        ReleaseBackdropArray();
        if ((nuint)_glassH != 0) { WebGPU_FFI.BufferDestroy(_glassH); _glassH.Release(); _glassH = default; }
        _glassCapacity = 0;
        if ((nuint)_liquidH != 0) { WebGPU_FFI.BufferDestroy(_liquidH); _liquidH.Release(); _liquidH = default; }
        _liquidCapacity = 0;
        if ((nuint)_blurPassH != 0) { WebGPU_FFI.BufferDestroy(_blurPassH); _blurPassH.Release(); _blurPassH = default; }
        if ((nuint)_samplerH != 0) { WebGPU_FFI.SamplerRelease(_samplerH); _samplerH = default; }
        if ((nuint)_blurLayoutH != 0) { WebGPU_FFI.BindGroupLayoutRelease(_blurLayoutH); _blurLayoutH = default; }
        if ((nuint)_blurPipelineH != 0) { _blurPipelineH.Release(); _blurPipelineH = default; }
    }

    // ---- Planning ---------------------------------------------------------------------------

    /// <summary>
    /// The window rect (logical px) a quad can draw in: its bounds grown by <paramref name="pad"/> (a shadow's reach
    /// instead for shadows), clipped.
    /// </summary>
    private static bool ScreenRect(in QuadPrimitive q, ReadOnlySpan<TransformPrimitive> transforms, float pad, out float x0, out float y0, out float x1, out float y1)
    {
        float reach = q.Kind == QuadPrimitive.KindShadow ? 3 * q.BorderWidth + 1 : pad;
        x0 = MathF.Max(q.Bounds.X - reach, q.Clip.X);
        y0 = MathF.Max(q.Bounds.Y - reach, q.Clip.Y);
        x1 = MathF.Min(q.Bounds.X + q.Bounds.Z + reach, q.Clip.X + q.Clip.Z);
        y1 = MathF.Min(q.Bounds.Y + q.Bounds.W + reach, q.Clip.Y + q.Clip.W);
        int ti = (int)q.Transform;
        if (ti != 0 && ti < transforms.Length)
        {
            ref readonly TransformPrimitive t = ref transforms[ti];
            Vector2 a = Map(t, x0, y0), b = Map(t, x1, y0), c = Map(t, x0, y1), d = Map(t, x1, y1);
            Vector2 min = Vector2.Min(Vector2.Min(a, b), Vector2.Min(c, d)), max = Vector2.Max(Vector2.Max(a, b), Vector2.Max(c, d));
            x0 = MathF.Max(min.X, t.ScreenClip.X);
            y0 = MathF.Max(min.Y, t.ScreenClip.Y);
            x1 = MathF.Min(max.X, t.ScreenClip.X + t.ScreenClip.Z);
            y1 = MathF.Min(max.Y, t.ScreenClip.Y + t.ScreenClip.W);
        }
        return x1 > x0 && y1 > y0;
    }

    private static Vector2 Map(in TransformPrimitive t, float x, float y) =>
        new(x * t.Linear.X + y * t.Linear.Z + t.Translation.X, x * t.Linear.Y + y * t.Linear.W + t.Translation.Y);

    /// <summary>Whether quad <paramref name="q"/> draws anything inside the window rect (x0, y0)-(x1, y1).</summary>
    // A shadow whose hole is exactly the next quad, a glass: that glass's own shadow.
    private static bool CastByGlass(ReadOnlySpan<QuadPrimitive> quads, ReadOnlySpan<TransformPrimitive> transforms, int j)
    {
        ref readonly QuadPrimitive q = ref quads[j];
        if (q.Kind != QuadPrimitive.KindShadow || q.Transform != 0 || j + 1 >= quads.Length) return false;
        ref readonly QuadPrimitive glass = ref quads[j + 1];
        if (!glass.IsGlass) return false;
        if (!ScreenRect(glass, transforms, 0, out float x0, out float y0, out float x1, out float y1)) return false;
        return HoleIs(q, x0, y0, x1, y1);
    }

    private static bool HoleIs(in QuadPrimitive q, float x0, float y0, float x1, float y1)
    {
        float spread = q.BorderColor.Z;
        float hx0 = q.Bounds.X + spread - q.BorderColor.X, hy0 = q.Bounds.Y + spread - q.BorderColor.Y;
        float hx1 = q.Bounds.X + q.Bounds.Z - spread - q.BorderColor.X, hy1 = q.Bounds.Y + q.Bounds.W - spread - q.BorderColor.Y;
        const float e = 0.01f;
        return MathF.Abs(hx0 - x0) < e && MathF.Abs(hy0 - y0) < e && MathF.Abs(hx1 - x1) < e && MathF.Abs(hy1 - y1) < e;
    }

    private static bool DrawsInside(in QuadPrimitive q, ReadOnlySpan<TransformPrimitive> transforms, float x0, float y0, float x1, float y1)
    {
        if (!ScreenRect(q, transforms, 1, out float a0, out float b0, out float a1, out float b1)) return false;
        if (a1 <= x0 || a0 >= x1 || b1 <= y0 || b0 >= y1) return false;
        if (q.Kind == QuadPrimitive.KindShadow && q.Transform == 0)
        {
            // A shadow isn't drawn under the box that casts it: when that box covers the rect, it draws nothing there.
            float spread = q.BorderColor.Z;
            float hx0 = q.Bounds.X + spread - q.BorderColor.X, hy0 = q.Bounds.Y + spread - q.BorderColor.Y;
            float hx1 = q.Bounds.X + q.Bounds.Z - spread - q.BorderColor.X, hy1 = q.Bounds.Y + q.Bounds.W - spread - q.BorderColor.Y;
            // The common case is the glass's own shadow, whose hole is exactly the glass's box, rounded the same.
            if (HoleIs(q, x0, y0, x1, y1)) return false;
            float r = MathF.Max(0, q.CornerRadii.X - spread) * 0.2929f; // how far the hole's corners round inward
            if (hx0 + r <= x0 && hy0 + r <= y0 && hx1 - r >= x1 && hy1 - r >= y1) return false;
        }
        return true;
    }

    /// <summary>
    /// Splits the frame at glass: fills <see cref="_segments"/> and each glass's backdrop layer in
    /// <see cref="_glassUpload"/>. Returns the number of segments.
    /// </summary>
    private int PlanBackdrops(ReadOnlySpan<QuadPrimitive> quads, ReadOnlySpan<TransformPrimitive> transforms, ReadOnlySpan<GlassPrimitive> glasses)
    {
        int count = 0;
        int since = 0; // first quad drawn after the current segment's capture
        for (int g = 0; g < quads.Length; g++)
        {
            ref readonly QuadPrimitive q = ref quads[g];
            if (!q.IsGlass) continue;
            int gi = (int)q.Glass;
            if ((uint)gi >= (uint)glasses.Length) continue;
            if (!ScreenRect(q, transforms, 0, out float x0, out float y0, out float x1, out float y1))
            {
                _glassUpload[gi].Look.Z = -1;
                continue;
            }
            bool join = count > 0;
            if (join)
                for (int j = since; j < g && join; j++)
                    if (DrawsInside(quads[j], transforms, x0, y0, x1, y1))
                    {
                        // Glass sharing a backdrop doesn't see the other glass's shadows, so a row of glass
                        // pills is one capture, not one each.
                        if (CastByGlass(quads, transforms, j)) continue;
                        join = false;
                    }
            if (!join && count < MaxSegments)
            {
                ref Segment s = ref _segments[count];
                s.Start = g;
                s.X0 = x0; s.Y0 = y0; s.X1 = x1; s.Y1 = y1;
                s.Sigma = glasses[gi].Lens.X;
                s.Depth = glasses[gi].Lens.Y * (1 + glasses[gi].Lens.W); // the colour split reads further out
                s.Layer = Math.Min(count, BackdropLayers - 1);
                s.Reused = false;
                count++;
                since = g;
            }
            else
            {
                ref Segment s = ref _segments[count - 1];
                s.X0 = MathF.Min(s.X0, x0); s.Y0 = MathF.Min(s.Y0, y0);
                s.X1 = MathF.Max(s.X1, x1); s.Y1 = MathF.Max(s.Y1, y1);
                s.Sigma = MathF.Max(s.Sigma, glasses[gi].Lens.X);
                s.Depth = MathF.Max(s.Depth, glasses[gi].Lens.Y * (1 + glasses[gi].Lens.W));
            }
            _glassUpload[gi].Look.Z = _segments[count - 1].Layer;
        }
        return count;
    }

    // ---- Regions ----------------------------------------------------------------------------

    private struct Regions
    {
        public int OX0, OY0, OX1, OY1;   // quarter texels written by the last blur (under the glass)
        public int AX0, AY0, AX1, AY1;   // quarter texels the passes read (the blur's reach around it)
        public float SigmaQ;
        public int Radius;
    }

    private Regions RegionsOf(in Segment s, float scale)
    {
        int qw = (int)Quarter(_width), qh = (int)Quarter(_height);
        Regions r;
        r.SigmaQ = MathF.Max(0.75f, s.Sigma * scale / 4);
        r.Radius = Math.Min(MaxBlurRadius, (int)MathF.Ceiling(3 * r.SigmaQ));
        if ((r.Radius & 1) != 0) r.Radius++; // taps go in pairs
        // The lens reads up to its depth outside the glass.
        float pad = MathF.Max(0, s.Depth) * scale / 4 + 1;
        r.OX0 = Math.Clamp((int)MathF.Floor((s.X0 * scale + _origin) / 4 - pad), 0, qw);
        r.OY0 = Math.Clamp((int)MathF.Floor((s.Y0 * scale + _origin) / 4 - pad), 0, qh);
        r.OX1 = Math.Clamp((int)MathF.Ceiling((s.X1 * scale + _origin) / 4 + pad), 0, qw);
        r.OY1 = Math.Clamp((int)MathF.Ceiling((s.Y1 * scale + _origin) / 4 + pad), 0, qh);
        int m = r.Radius + 1;
        r.AX0 = Math.Max(0, r.OX0 - m);
        r.AY0 = Math.Max(0, r.OY0 - m);
        r.AX1 = Math.Min(qw, r.OX1 + m);
        r.AY1 = Math.Min(qh, r.OY1 + m);
        return r;
    }

    private static ulong Mix(ulong h, ulong v)
    {
        h ^= v * 0x9E3779B97F4A7C15UL;
        return BitOperations.RotateLeft(h, 27) * 0x94D049BB133111EBUL;
    }

    private static ulong Mix(ulong h, ReadOnlySpan<byte> bytes)
    {
        ReadOnlySpan<ulong> words = MemoryMarshal.Cast<byte, ulong>(bytes);
        for (int i = 0; i < words.Length; i++) h = Mix(h, words[i]);
        return h;
    }

    /// <summary>A hash of everything that decides a backdrop: the quads drawn before it within its reach, and its region.</summary>
    private ulong BackdropHash(ReadOnlySpan<QuadPrimitive> quads, ReadOnlySpan<TransformPrimitive> transforms, ReadOnlySpan<LiquidShape> liquids, in Segment s, in Regions r, float scale, ColorF clear)
    {
        float x0 = (r.AX0 * 4 - _origin) / scale, y0 = (r.AY0 * 4 - _origin) / scale, x1 = (r.AX1 * 4 - _origin) / scale, y1 = (r.AY1 * 4 - _origin) / scale;
        ulong h = Mix(0xCBF29CE484222325UL, ((ulong)(uint)r.OX0 << 32) | (uint)r.OY0);
        h = Mix(h, ((ulong)(uint)r.OX1 << 32) | (uint)r.OY1);
        h = Mix(h, ((ulong)(uint)r.AX0 << 48) ^ ((ulong)(uint)r.AY0 << 32) ^ ((ulong)(uint)r.AX1 << 16) ^ (uint)r.AY1);
        h = Mix(h, ((ulong)BitConverter.SingleToUInt32Bits(r.SigmaQ) << 32) | BitConverter.SingleToUInt32Bits(scale));
        h = Mix(h, ((ulong)BitConverter.SingleToUInt32Bits(clear.R) << 32) | BitConverter.SingleToUInt32Bits(clear.G));
        h = Mix(h, ((ulong)BitConverter.SingleToUInt32Bits(clear.B) << 32) | BitConverter.SingleToUInt32Bits(clear.A));
        h = Mix(h, ((ulong)(uint)_atlasVersion << 40) ^ ((ulong)(uint)_colorAtlasVersion << 20) ^ (uint)_imageAtlasVersion);
        for (int j = 0; j < s.Start; j++)
        {
            ref readonly QuadPrimitive q = ref quads[j];
            if (!ScreenRect(q, transforms, 1, out float a0, out float b0, out float a1, out float b1)) continue;
            if (a1 <= x0 || a0 >= x1 || b1 <= y0 || b0 >= y1) continue;
            h = Mix(h, (ulong)j);
            h = Mix(h, MemoryMarshal.AsBytes(new ReadOnlySpan<QuadPrimitive>(in q)));
            int ti = (int)q.Transform;
            if (ti != 0 && ti < transforms.Length) h = Mix(h, MemoryMarshal.AsBytes(transforms.Slice(ti, 1)));
            if (q.Kind == QuadPrimitive.KindLiquid)
            {
                int start = (int)q.LiquidStart, n = (int)q.LiquidCount;
                if (start >= 0 && n > 0 && start + n <= liquids.Length) h = Mix(h, MemoryMarshal.AsBytes(liquids.Slice(start, n)));
            }
        }
        return h;
    }

    // ---- Encoding ---------------------------------------------------------------------------

    private void SetBlurPass(int index, uint srcW, uint srcH, float dirX, float dirY, float sigma, int radius)
    {
        ref BlurPass p = ref _blurPasses[index];
        p.InvSrcW = 1f / srcW;
        p.InvSrcH = 1f / srcH;
        p.DirX = dirX;
        p.DirY = dirY;
        p.Sigma = sigma;
        p.Radius = radius;
    }

    /// <summary>Fills the blur parameters of segment <paramref name="k"/> (four passes from index 4k).</summary>
    private void PrepareBlur(int k, in Regions r)
    {
        int b = k * PassesPerSegment;
        SetBlurPass(b + 0, _width, _height, 0, 0, 0, 0);
        SetBlurPass(b + 1, Half(_width), Half(_height), 0, 0, 0, 0);
        SetBlurPass(b + 2, Quarter(_width), Quarter(_height), 1, 0, r.SigmaQ, r.Radius);
        SetBlurPass(b + 3, Quarter(_width), Quarter(_height), 0, 1, r.SigmaQ, r.Radius);
    }

    private void BlurPassDraw(CommandEncoderHandle encoder, TextureViewHandle target, BindGroupHandle source, int pass, int x0, int y0, int x1, int y1)
    {
        if (x1 <= x0 || y1 <= y0) return;
        var color = new RenderPassColorAttachmentFFI { View = target, LoadOp = LoadOp.Load, StoreOp = StoreOp.Store, DepthSlice = uint.MaxValue };
        var desc = new RenderPassDescriptorFFI { ColorAttachmentCount = 1, ColorAttachments = &color };
        RenderPassEncoderHandle p = WebGPU_FFI.CommandEncoderBeginRenderPass(encoder, &desc);
        WebGPU_FFI.RenderPassEncoderSetPipeline(p, _blurPipelineH);
        WebGPU_FFI.RenderPassEncoderSetBindGroup(p, 0, source, 0, null);
        WebGPU_FFI.RenderPassEncoderSetScissorRect(p, (uint)x0, (uint)y0, (uint)(x1 - x0), (uint)(y1 - y0));
        WebGPU_FFI.RenderPassEncoderDraw(p, 3, 1, 0, (uint)pass);
        WebGPU_FFI.RenderPassEncoderEnd(p);
        WebGPU_FFI.RenderPassEncoderRelease(p);
    }

    /// <summary>Copies the region under segment <paramref name="k"/> out of the frame and blurs it into its layer.</summary>
    private void EncodeBackdrop(CommandEncoderHandle encoder, int k, in Regions r)
    {
        ref Segment s = ref _segments[k];
        uint fx0 = (uint)(r.AX0 * 4), fy0 = (uint)(r.AY0 * 4);
        uint fx1 = Math.Min(_width, (uint)(r.AX1 * 4)), fy1 = Math.Min(_height, (uint)(r.AY1 * 4));
        if (fx1 <= fx0 || fy1 <= fy0) return;
        var src = new TexelCopyTextureInfoFFI { Texture = _frameTexture, MipLevel = 0, Origin = new Origin3D { X = fx0, Y = fy0, Z = 0 }, Aspect = TextureAspect.All };
        var dst = new TexelCopyTextureInfoFFI { Texture = _captureH, MipLevel = 0, Origin = new Origin3D { X = fx0, Y = fy0, Z = 0 }, Aspect = TextureAspect.All };
        var extent = new Extent3D { Width = fx1 - fx0, Height = fy1 - fy0, DepthOrArrayLayers = 1 };
        WebGPU_FFI.CommandEncoderCopyTextureToTexture(encoder, &src, &dst, &extent);
        int b = k * PassesPerSegment;
        int hw = (int)Half(_width), hh = (int)Half(_height);
        BlurPassDraw(encoder, _halfViewH, _bgDown1H, b + 0, r.AX0 * 2, r.AY0 * 2, Math.Min(hw, r.AX1 * 2), Math.Min(hh, r.AY1 * 2));
        BlurPassDraw(encoder, _quarterAViewH, _bgDown2H, b + 1, r.AX0, r.AY0, r.AX1, r.AY1);
        BlurPassDraw(encoder, _quarterBViewH, _bgBlurXH, b + 2, r.OX0, r.AY0, r.OX1, r.AY1);
        BlurPassDraw(encoder, _layerViewH[s.Layer], _bgBlurYH, b + 3, r.OX0, r.OY0, r.OX1, r.OY1);
    }
}
