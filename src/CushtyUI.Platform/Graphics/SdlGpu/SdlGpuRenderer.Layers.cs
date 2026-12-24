using CushtyUI.Rendering;

namespace CushtyUI.Graphics.SdlGpu;

// Layers. A group the scene fades as one (Scene.Layers) is drawn into a texture of the window's size,
// the texture of its depth, and the quad after it (QuadPrimitive.KindLayer) draws that texture at the
// group's opacity into what is drawn around it. Only the group's own area is cleared and drawn (scissor).
internal sealed unsafe partial class SdlGpuRenderer
{
    private const int LayerDepths = FramePlan.MaxLayerDepths;

    private readonly nint[] _layerTextures = new nint[LayerDepths + 1];
    private uint _layerWidth, _layerHeight;
    private int _layerDepths;
    private nint _noLayerTexture;
    private nint _clearPipeline;

    public int LastLayers { get; private set; }
    public int LastPasses => _plan.PassCount;

    private void CreateLayerBasics()
    {
        _noLayerTexture = CreateTexture2D(1, 1, 1, _format, SdlGpuTextureUsageFlags.Sampler);

        nint vertexShader = SdlGpuShaders.CreateShader(
            _device, _shaderFormat, "clear", SdlGpuShaderStage.Vertex,
            numSamplers: 0, numStorageBuffers: 0, numUniformBuffers: 0);
        nint fragmentShader = SdlGpuShaders.CreateShader(
            _device, _shaderFormat, "clear", SdlGpuShaderStage.Fragment,
            numSamplers: 0, numStorageBuffers: 0, numUniformBuffers: 0);
        try
        {
            var colorTarget = new SdlGpuColorTargetDescription
            {
                Format = _format,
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
            _clearPipeline = SdlGpu.SDL_CreateGPUGraphicsPipeline(_device, &pipelineInfo);
            if (_clearPipeline == 0)
            {
                throw new InvalidOperationException(
                    "SDL_CreateGPUGraphicsPipeline(clear) failed: " + SdlGpu.GetError());
            }
        }
        finally
        {
            SdlGpu.SDL_ReleaseGPUShader(_device, vertexShader);
            SdlGpu.SDL_ReleaseGPUShader(_device, fragmentShader);
        }
    }

    private void EnsureLayerTextures(int depths)
    {
        uint width = FramePlan.Room(_layerWidth, _width, MaxTextureSide);
        uint height = FramePlan.Room(_layerHeight, _height, MaxTextureSide);
        if (_layerWidth != width || _layerHeight != height)
        {
            ReleaseLayerTextures();
        }

        if (depths <= _layerDepths)
        {
            return;
        }

        _layerWidth = width;
        _layerHeight = height;
        for (int layerDepth = _layerDepths + 1; layerDepth <= depths; layerDepth++)
        {
            _layerTextures[layerDepth] = CreateTexture2D(
                width, height, 1, _format,
                SdlGpuTextureUsageFlags.Sampler | SdlGpuTextureUsageFlags.ColorTarget);
        }

        _layerDepths = depths;
    }

    private void ReleaseLayerTextures()
    {
        for (int layerDepth = 1; layerDepth <= LayerDepths; layerDepth++)
        {
            ReleaseTexture(ref _layerTextures[layerDepth]);
        }

        _layerDepths = 0;
        _layerWidth = _layerHeight = 0;
    }

    private void ReleaseLayers()
    {
        ReleaseLayerTextures();
        ReleaseTexture(ref _noLayerTexture);
        if (_clearPipeline != 0)
        {
            SdlGpu.SDL_ReleaseGPUGraphicsPipeline(_device, _clearPipeline);
            _clearPipeline = 0;
        }
    }

    private nint LayerSource(int layerDepth)
        => layerDepth + 1 <= _layerDepths ? _layerTextures[layerDepth + 1] : _noLayerTexture;
}
