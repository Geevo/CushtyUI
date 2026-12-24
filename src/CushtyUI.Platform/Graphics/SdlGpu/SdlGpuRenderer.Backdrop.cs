using CushtyUI.Rendering;
using CushtyUI.Scene;

namespace CushtyUI.Graphics.SdlGpu;

// Glass backdrops. A frame with glass draws everything before a glass segment into a sampleable main target
// (_sceneTexture in windowed mode, _targetTexture in offscreen mode), then halves and blurs the region under
// the glass directly from that target (no separate capture copy!) into a layer of _backdropTexture (RGBA16F),
// then resumes drawing with the glass quad sampling that layer.
internal sealed unsafe partial class SdlGpuRenderer
{
    private nint _blurPipeline;
    private nint _glassBuffer;
    private uint _glassCapacity;
    private nint _liquidBuffer;
    private uint _liquidCapacity;

    private uint _backdropWidth, _backdropHeight;
    private nint _halfTexture, _blurredXTexture, _backdropTexture;

    public int LastBackdropBlurs => _plan.Blurs;
    public int LastBackdropSegments => _plan.SegmentCount;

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
            width, height, FramePlan.BackdropLayers,
            SdlGpuTextureFormat.R16G16B16A16Float,
            SdlGpuTextureUsageFlags.Sampler | SdlGpuTextureUsageFlags.ColorTarget);
        _plan.ForgetBackdrops();
    }

    private void EnsureBackdropTextures()
    {
        uint width = FramePlan.Room(_backdropWidth, _width, MaxTextureSide);
        uint height = FramePlan.Room(_backdropHeight, _height, MaxTextureSide);
        if (_backdropWidth == width && _backdropHeight == height && _halfTexture != 0)
        {
            return;
        }

        ReleaseBackdropTextures();
        _backdropWidth = width;
        _backdropHeight = height;
        const SdlGpuTextureUsageFlags ScratchUsage =
            SdlGpuTextureUsageFlags.Sampler | SdlGpuTextureUsageFlags.ColorTarget;
        uint halfWidth = FramePlan.Half(width);
        uint halfHeight = FramePlan.Half(height);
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

    private void BlurPassDraw(
        nint cmd, nint targetTexture, uint targetLayer, nint sourceTexture, in FramePlan.BlurPass pass,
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
            Width = FramePlan.Half(_backdropWidth),
            Height = FramePlan.Half(_backdropHeight),
            MinDepth = 0,
            MaxDepth = 1,
        };
        SdlGpu.SDL_SetGPUViewport(renderPass, &viewport);
        var scissor = new SdlRect { X = x0, Y = y0, Width = x1 - x0, Height = y1 - y0 };
        SdlGpu.SDL_SetGPUScissor(renderPass, &scissor);

        FramePlan.BlurPass passData = pass;
        SdlGpu.SDL_PushGPUFragmentUniformData(cmd, 0, &passData, (uint)sizeof(FramePlan.BlurPass));
        SdlGpu.SDL_BindGPUGraphicsPipeline(renderPass, _blurPipeline);
        var binding = new SdlGpuTextureSamplerBinding { Texture = sourceTexture, Sampler = _linearSampler };
        SdlGpu.SDL_BindGPUFragmentSamplers(renderPass, 0, &binding, 1);
        SdlGpu.SDL_DrawGPUPrimitives(renderPass, 3, 1, 0, 0);
        SdlGpu.SDL_EndGPURenderPass(renderPass);
    }

    private void EncodeBackdrop(nint cmd, nint mainTarget, int segmentIndex)
    {
        ref readonly FramePlan.Segment segment = ref _plan.SegmentAt(segmentIndex);
        FramePlan.Regions regions = segment.Regions;
        BlurPassDraw(
            cmd, _halfTexture, 0, mainTarget, _plan.BlurPassAt(segmentIndex, 0),
            regions.ReadX0, regions.ReadY0, regions.ReadX1, regions.ReadY1);
        BlurPassDraw(
            cmd, _blurredXTexture, 0, _halfTexture, _plan.BlurPassAt(segmentIndex, 1),
            regions.WrittenX0, regions.ReadY0, regions.WrittenX1, regions.ReadY1);
        BlurPassDraw(
            cmd, _backdropTexture, (uint)segment.Layer, _blurredXTexture, _plan.BlurPassAt(segmentIndex, 2),
            regions.WrittenX0, regions.WrittenY0, regions.WrittenX1, regions.WrittenY1);
    }
}
