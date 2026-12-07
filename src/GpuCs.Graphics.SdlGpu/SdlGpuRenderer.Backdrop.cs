using System.Numerics;
using System.Runtime.InteropServices;
using GpuCs.Scene;

namespace GpuCs.Graphics.SdlGpu;

// Glass backdrops. A frame with glass draws everything before a glass segment into a sampleable main target
// (_sceneTexture in windowed mode, _targetTexture in offscreen mode), then halves and blurs the region under
// the glass directly from that target (no separate capture copy!) into a layer of _backdropTexture (RGBA16F),
// then resumes drawing with the glass quad sampling that layer.
public sealed unsafe partial class SdlGpuRenderer
{
    private const int BackdropLayers = 4;
    private const int MaxSegments = 32;
    private const int PassesPerSegment = 3;
    private const int MaxBlurRadius = 48;

    [StructLayout(LayoutKind.Sequential)]
    private struct BlurPass
    {
        public float InverseSourceWidth, InverseSourceHeight, DirX, DirY, Sigma, Radius, MaxU, MaxV;
    }

    private struct Segment
    {
        public int Start;
        public float X0, Y0, X1, Y1;
        public float Sigma;
        public float Depth;
        public int Layer;
        public bool Reused;
    }

    private nint _blurPipeline;
    private nint _glassBuffer;
    private uint _glassCapacity;
    private GlassPrimitive[] _glassUpload = new GlassPrimitive[4];
    private nint _liquidBuffer;
    private uint _liquidCapacity;
    private readonly BlurPass[] _blurPasses = new BlurPass[MaxSegments * PassesPerSegment];
    private readonly Segment[] _segments = new Segment[MaxSegments];

    private uint _backdropWidth, _backdropHeight;
    private nint _halfTexture, _blurredXTexture, _backdropTexture;
    private readonly ulong[] _layerHash = new ulong[BackdropLayers];
    private readonly bool[] _layerValid = new bool[BackdropLayers];

    public int LastBackdropBlurs { get; private set; }
    public int LastBackdropSegments { get; private set; }

    private void CreateBackdropBasics()
    {
        nint vertexShader = SdlGpuShaders.CreateShader(
            _device, _shaderFormat, "blur", SdlGpuShaderStage.Vertex,
            numSamplers: 0, numStorageBuffers: 0, numUniformBuffers: 0);
        nint fragmentShader = SdlGpuShaders.CreateShader(
            _device, _shaderFormat, "blur", SdlGpuShaderStage.Fragment,
            numSamplers: 1, numStorageBuffers: 0, numUniformBuffers: 1);
        try
        {
            var colorTarget = new SdlGpuColorTargetDescription
            {
                Format = SdlGpuTextureFormat.R16G16B16A16Float,
                BlendState = new SdlGpuColorTargetBlendState
                {
                    ColorWriteMask = SdlGpuColorComponentFlags.All,
                    EnableBlend = 0,
                },
            };
            var pipelineInfo = new SdlGpuGraphicsPipelineCreateInfo
            {
                VertexShader = vertexShader,
                FragmentShader = fragmentShader,
                PrimitiveType = SdlGpuPrimitiveType.TriangleList,
                RasterizerState = new SdlGpuRasterizerState
                {
                    FillMode = SdlGpuFillMode.Fill,
                    CullMode = SdlGpuCullMode.None,
                    FrontFace = SdlGpuFrontFace.CounterClockwise,
                },
                MultisampleState = new SdlGpuMultisampleState { SampleCount = SdlGpuSampleCount.Count1 },
                TargetInfo = new SdlGpuGraphicsPipelineTargetInfo
                {
                    ColorTargetDescriptions = &colorTarget,
                    NumColorTargets = 1,
                },
            };
            _blurPipeline = SdlGpu.SDL_CreateGPUGraphicsPipeline(_device, &pipelineInfo);
            if (_blurPipeline == 0)
            {
                throw new InvalidOperationException(
                    "SDL_CreateGPUGraphicsPipeline(blur) failed: " + SdlGpu.GetError());
            }
        }
        finally
        {
            SdlGpu.SDL_ReleaseGPUShader(_device, vertexShader);
            SdlGpu.SDL_ReleaseGPUShader(_device, fragmentShader);
        }

        EnsureGlassCapacity(4);
        EnsureLiquidCapacity(8);
        CreateBackdropArray(1, 1);
    }

    private void EnsureGlassCapacity(int count)
    {
        if ((uint)count <= _glassCapacity)
        {
            return;
        }

        uint capacity = Math.Max(4u, _glassCapacity);
        while (capacity < (uint)count)
        {
            capacity *= 2;
        }

        if (_glassCapacity > 0)
        {
            QuadBufferGrowths++;
        }

        ReleaseBuffer(ref _glassBuffer);
        _glassCapacity = capacity;
        _glassBuffer = CreateStorageBuffer(capacity * GlassPrimitive.SizeInBytes);
        if (_glassUpload.Length < (int)capacity)
        {
            Array.Resize(ref _glassUpload, (int)capacity);
        }
    }

    private void EnsureLiquidCapacity(int count)
    {
        if ((uint)count <= _liquidCapacity)
        {
            return;
        }

        uint capacity = Math.Max(8u, _liquidCapacity);
        while (capacity < (uint)count)
        {
            capacity *= 2;
        }

        if (_liquidCapacity > 0)
        {
            QuadBufferGrowths++;
        }

        ReleaseBuffer(ref _liquidBuffer);
        _liquidCapacity = capacity;
        _liquidBuffer = CreateStorageBuffer(capacity * LiquidShape.SizeInBytes);
    }

    private void CreateBackdropArray(uint width, uint height)
    {
        ReleaseTexture(ref _backdropTexture);
        _backdropTexture = CreateTexture2D(
            width, height, BackdropLayers,
            SdlGpuTextureFormat.R16G16B16A16Float,
            SdlGpuTextureUsageFlags.Sampler | SdlGpuTextureUsageFlags.ColorTarget);
        for (int i = 0; i < BackdropLayers; i++)
        {
            _layerValid[i] = false;
        }
    }

    private static uint Half(uint size) => (size + 1) / 2;

    private const uint RoomStep = 128, RoomKept = 256;

    internal static uint Room(uint allocated, uint needed, uint limit)
    {
        if (needed <= allocated && allocated - needed < RoomKept)
        {
            return allocated;
        }

        uint roomy = (needed + RoomStep - 1) / RoomStep * RoomStep;
        return Math.Max(needed, Math.Min(roomy, limit));
    }

    private void EnsureBackdropTextures()
    {
        uint width = Room(_backdropWidth, _width, MaxTextureSide);
        uint height = Room(_backdropHeight, _height, MaxTextureSide);
        if (_backdropWidth == width && _backdropHeight == height && _halfTexture != 0)
        {
            return;
        }

        ReleaseBackdropTextures();
        _backdropWidth = width;
        _backdropHeight = height;
        const SdlGpuTextureUsageFlags ScratchUsage =
            SdlGpuTextureUsageFlags.Sampler | SdlGpuTextureUsageFlags.ColorTarget;
        uint halfWidth = Half(width);
        uint halfHeight = Half(height);
        _halfTexture = CreateTexture2D(halfWidth, halfHeight, 1, SdlGpuTextureFormat.R16G16B16A16Float, ScratchUsage);
        _blurredXTexture = CreateTexture2D(
            halfWidth, halfHeight, 1, SdlGpuTextureFormat.R16G16B16A16Float, ScratchUsage);
        CreateBackdropArray(halfWidth, halfHeight);
    }

    private void ReleaseBackdropTextures()
    {
        ReleaseTexture(ref _halfTexture);
        ReleaseTexture(ref _blurredXTexture);
        _backdropWidth = _backdropHeight = 0;
    }

    private void ReleaseBackdrop()
    {
        ReleaseBackdropTextures();
        ReleaseTexture(ref _backdropTexture);
        ReleaseBuffer(ref _glassBuffer);
        _glassCapacity = 0;
        ReleaseBuffer(ref _liquidBuffer);
        _liquidCapacity = 0;
        if (_blurPipeline != 0)
        {
            SdlGpu.SDL_ReleaseGPUGraphicsPipeline(_device, _blurPipeline);
            _blurPipeline = 0;
        }
    }

    // ---- Planning (identical to WebGpuRenderer.Backdrop.cs) ----------------------------------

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
            float spread = quad.BorderColor.Z;
            float holeX0 = quad.Bounds.X + spread - quad.BorderColor.X;
            float holeY0 = quad.Bounds.Y + spread - quad.BorderColor.Y;
            float holeX1 = quad.Bounds.X + quad.Bounds.Z - spread - quad.BorderColor.X;
            float holeY1 = quad.Bounds.Y + quad.Bounds.W - spread - quad.BorderColor.Y;
            if (HoleIs(quad, x0, y0, x1, y1))
            {
                return false;
            }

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

    private static float ReachOf(in GlassPrimitive glass) => (glass.Lens.Y * (1 + glass.Lens.W)) + glass.Surface.Y;

    private int PlanBackdrops(
        ReadOnlySpan<QuadPrimitive> quads, ReadOnlySpan<TransformPrimitive> transforms,
        ReadOnlySpan<GlassPrimitive> glasses)
    {
        int count = 0;
        int since = 0;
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

    private struct Regions
    {
        public int WrittenX0, WrittenY0, WrittenX1, WrittenY1;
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
            regions.Radius++;
        }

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

    private void PrepareBlur(int segmentIndex, in Regions regions)
    {
        int firstPass = segmentIndex * PassesPerSegment;
        uint sourceWidth = IsOffscreen ? _width : _sceneWidth;
        uint sourceHeight = IsOffscreen ? _height : _sceneHeight;
        uint halfWidth = Half(_backdropWidth);
        uint halfHeight = Half(_backdropHeight);
        uint usedWidth = Half(_width);
        uint usedHeight = Half(_height);
        SetBlurPass(firstPass + 0, sourceWidth, sourceHeight, _width, _height, 0, 0, 0, 0);
        SetBlurPass(
            firstPass + 1, halfWidth, halfHeight, usedWidth, usedHeight, 1, 0, regions.BlurSigma, regions.Radius);
        SetBlurPass(
            firstPass + 2, halfWidth, halfHeight, usedWidth, usedHeight, 0, 1, regions.BlurSigma, regions.Radius);
    }

    private void BlurPassDraw(
        nint cmd, nint targetTexture, uint targetLayer, nint sourceTexture, int passIndex,
        int x0, int y0, int x1, int y1)
    {
        if (x1 <= x0 || y1 <= y0)
        {
            return;
        }

        var colorTarget = new SdlGpuColorTargetInfo
        {
            Texture = targetTexture,
            MipLevel = 0,
            LayerOrDepthPlane = targetLayer,
            LoadOp = SdlGpuLoadOp.Load,
            StoreOp = SdlGpuStoreOp.Store,
            Cycle = 0,
        };
        nint renderPass = SdlGpu.SDL_BeginGPURenderPass(cmd, &colorTarget, 1, null);
        var viewport = new SdlGpuViewport
        {
            X = 0,
            Y = 0,
            Width = Half(_backdropWidth),
            Height = Half(_backdropHeight),
            MinDepth = 0,
            MaxDepth = 1,
        };
        SdlGpu.SDL_SetGPUViewport(renderPass, &viewport);
        var scissor = new SdlRect { X = x0, Y = y0, Width = x1 - x0, Height = y1 - y0 };
        SdlGpu.SDL_SetGPUScissor(renderPass, &scissor);

        BlurPass passData = _blurPasses[passIndex];
        SdlGpu.SDL_PushGPUFragmentUniformData(cmd, 0, &passData, (uint)sizeof(BlurPass));
        SdlGpu.SDL_BindGPUGraphicsPipeline(renderPass, _blurPipeline);
        var binding = new SdlGpuTextureSamplerBinding { Texture = sourceTexture, Sampler = _linearSampler };
        SdlGpu.SDL_BindGPUFragmentSamplers(renderPass, 0, &binding, 1);
        SdlGpu.SDL_DrawGPUPrimitives(renderPass, 3, 1, 0, 0);
        SdlGpu.SDL_EndGPURenderPass(renderPass);
    }

    private void EncodeBackdrop(nint cmd, nint mainTarget, int segmentIndex, in Regions regions)
    {
        ref Segment segment = ref _segments[segmentIndex];
        int firstPass = segmentIndex * PassesPerSegment;
        BlurPassDraw(
            cmd, _halfTexture, 0, mainTarget, firstPass + 0,
            regions.ReadX0, regions.ReadY0, regions.ReadX1, regions.ReadY1);
        BlurPassDraw(
            cmd, _blurredXTexture, 0, _halfTexture, firstPass + 1,
            regions.WrittenX0, regions.ReadY0, regions.WrittenX1, regions.ReadY1);
        BlurPassDraw(
            cmd, _backdropTexture, (uint)segment.Layer, _blurredXTexture, firstPass + 2,
            regions.WrittenX0, regions.WrittenY0, regions.WrittenX1, regions.WrittenY1);
    }
}
