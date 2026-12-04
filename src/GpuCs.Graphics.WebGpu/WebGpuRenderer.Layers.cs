using GpuCs.Scene;
using WebGpuSharp;
using WebGpuSharp.FFI;

namespace GpuCs.Graphics.WebGpu;

// Layers. A group the scene fades as one (Scene.Layers) is drawn into a texture of the window's size, the texture of
// its depth, and the quad after it (QuadPrimitive.KindLayer) draws that texture at the group's opacity into what is
// drawn around it: the window, or the layer of the group it is in. Only the group's own area of the texture is cleared
// and drawn (a scissor), so a small group costs little however big the window. A frame without layers draws as before.
public sealed unsafe partial class WebGpuRenderer
{
    private const int LayerDepths = Scene.Scene.MaxLayerDepth;

    private struct Pass
    {
        public int Target;         // 0: the window; d: the layer texture of depth d
        public int Start, End;     // quads drawn
        public bool Clear;         // the window: cleared to the clear colour; a layer: its scissor cleared to nothing
        public int Area;           // into a layer: its composite quad, whose bounds are its area (-1 for the window)
        public int Backdrop;       // a glass segment to capture after the pass, or -1
    }

    private struct OpenLayer
    {
        public int End;
    }

    // Index d: the texture layers of depth d draw into (1 to LayerDepths; 0 unused).
    private readonly TextureHandle[] _layerTextures = new TextureHandle[LayerDepths + 1];
    private readonly TextureViewHandle[] _layerViews = new TextureViewHandle[LayerDepths + 1];
    // Index d: what quads drawn at depth d bind, the layer texture of depth d + 1 at binding 10 (0 is _bindGroupH).
    private readonly BindGroupHandle[] _layerBindGroups = new BindGroupHandle[LayerDepths + 1];
    private uint _layerWidth, _layerHeight;
    private int _layerDepths;
    private TextureHandle _noLayerTexture;
    private TextureViewHandle _noLayerView;
    private RenderPipelineHandle _clearPipeline;
    private Pass[] _passes = new Pass[8];
    private LayerSpan[] _layerOrder = new LayerSpan[8];
    private readonly OpenLayer[] _openLayers = new OpenLayer[LayerDepths + 1];

    /// <summary>Layers the last frame drew (groups faded as one).</summary>
    public int LastLayers { get; private set; }

    /// <summary>Render passes the last frame took: 1 without glass or layers.</summary>
    public int LastPasses { get; private set; }

    private const string ClearShader = """
@vertex
fn vs_main(@builtin(vertex_index) vi: u32) -> @builtin(position) vec4f {
    let p = vec2f(f32((vi << 1u) & 2u), f32(vi & 2u));
    return vec4f(p * 2.0 - 1.0, 0.0, 1.0);
}

@fragment
fn fs_main() -> @location(0) vec4f {
    return vec4f(0.0);
}

""";

    private void CreateLayerBasics()
    {
        // Until a frame has a layer, binding 10 is a 1x1 placeholder, so the quad shader's bindings stay valid.
        _noLayerTexture = CreateTexture2D(1, 1, 1, _format, TextureUsage.TextureBinding);
        _noLayerView = WebGPU_FFI.TextureCreateView(_noLayerTexture, null);

        // A layer's area is cleared with a triangle over the whole target, cut by the scissor, written without
        // blending.
        byte[] code = System.Text.Encoding.UTF8.GetBytes(ClearShader);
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

        var target = new ColorTargetStateFFI { Format = _format, WriteMask = ColorWriteMask.All };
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
        _clearPipeline = WebGPU_FFI.DeviceCreateRenderPipeline(_device, &pipeline);
        WebGPU_FFI.ShaderModuleRelease(module);
    }

    /// <summary>Makes layer textures down to <paramref name="depths"/> for the current size.</summary>
    private void EnsureLayerTextures(int depths)
    {
        // Kept with room to spare while the window fits (Room): a pass into one sets its viewport to the window's.
        uint width = Room(_layerWidth, _width, _maxTextureSide);
        uint height = Room(_layerHeight, _height, _maxTextureSide);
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
                width, height, 1, _format, TextureUsage.TextureBinding | TextureUsage.RenderAttachment);
            _layerViews[layerDepth] = WebGPU_FFI.TextureCreateView(_layerTextures[layerDepth], null);
        }

        _layerDepths = depths;
        RebuildBindGroup();
    }

    private void ReleaseLayerTextures()
    {
        for (int layerDepth = 1; layerDepth <= LayerDepths; layerDepth++)
        {
            Release(ref _layerTextures[layerDepth], ref _layerViews[layerDepth]);
        }

        _layerDepths = 0;
        _layerWidth = _layerHeight = 0;
        RebuildBindGroup();
    }

    private void ReleaseLayerBindGroups()
    {
        for (int layerDepth = 1; layerDepth <= LayerDepths; layerDepth++)
        {
            Release(ref _layerBindGroups[layerDepth]);
        }
    }

    private void ReleaseLayers()
    {
        ReleaseLayerBindGroups();
        for (int layerDepth = 1; layerDepth <= LayerDepths; layerDepth++)
        {
            Release(ref _layerTextures[layerDepth], ref _layerViews[layerDepth]);
        }

        _layerDepths = 0;
        _layerWidth = _layerHeight = 0;
        Release(ref _noLayerTexture, ref _noLayerView);
        if ((nuint)_clearPipeline != 0)
        {
            _clearPipeline.Release();
            _clearPipeline = default;
        }
    }

    // What binding 10 holds for quads drawn at depth d: the texture of the layers drawn into them.
    // Insertion order for layers: by start, and of two starting together the one ending later (the outer) first.
    private static bool StartsAfter(in LayerSpan layer, in LayerSpan other)
        => layer.Start > other.Start || (layer.Start == other.Start && layer.End < other.End);

    private TextureViewHandle LayerSource(int layerDepth)
        => layerDepth + 1 <= _layerDepths ? _layerViews[layerDepth + 1] : _noLayerView;

    private BindGroupHandle BindGroupAt(int depth) => depth == 0 ? _bindGroup : _layerBindGroups[depth];

    /// <summary>
    /// Splits the frame into passes: one on the window, plus, for each layer, one into its texture and one going on
    /// where it was drawn, and one going on after each glass backdrop. Returns the number of passes.
    /// </summary>
    private int PlanPasses(ReadOnlySpan<QuadPrimitive> quads, ReadOnlySpan<LayerSpan> layers, int segments)
    {
        // The scene lists layers as they ended (inner first); drawing needs them as they start (outer first).
        int layerCount = layers.Length;
        if (_layerOrder.Length < layerCount)
        {
            Array.Resize(ref _layerOrder, Math.Max(layerCount, _layerOrder.Length * 2));
        }

        layers.CopyTo(_layerOrder);
        for (int i = 1; i < layerCount; i++)
        {
            LayerSpan span = _layerOrder[i];
            int previous = i - 1;
            while (previous >= 0 && StartsAfter(_layerOrder[previous], span))
            {
                _layerOrder[previous + 1] = _layerOrder[previous];
                previous--;
            }

            _layerOrder[previous + 1] = span;
        }

        int count = 0, depth = 0, maxDepth = 0, position = 0, nextLayer = 0, nextSegment = 0;
        Begin(ref count, 0, 0, clear: true, area: -1);
        while (true)
        {
            int layerStart = nextLayer < layerCount ? _layerOrder[nextLayer].Start : int.MaxValue;
            int layerEnd = depth > 0 ? _openLayers[depth].End : int.MaxValue;
            int glass = depth == 0 && nextSegment < segments ? _segments[nextSegment].Start : int.MaxValue;
            int next = Math.Min(layerStart, Math.Min(layerEnd, glass));
            if (next == int.MaxValue)
            {
                break;
            }

            _passes[count - 1].End = next;
            position = next;
            if (next == layerEnd)
            {
                // The layer is drawn: go on where it is drawn into, starting with its composite quad.
                depth--;
                Begin(ref count, depth, position, clear: false, area: depth > 0 ? _openLayers[depth].End : -1);
            }
            else if (next == layerStart)
            {
                LayerSpan opened = _layerOrder[nextLayer++];
                depth++;
                maxDepth = Math.Max(maxDepth, depth);
                _openLayers[depth] = new OpenLayer { End = opened.End };
                Begin(ref count, depth, position, clear: true, area: opened.End);
            }
            else
            {
                _passes[count - 1].Backdrop = nextSegment++;
                Begin(ref count, 0, position, clear: false, area: -1);
            }
        }

        _passes[count - 1].End = quads.Length;
        if (maxDepth > 0)
        {
            EnsureLayerTextures(maxDepth);
        }

        return count;
    }

    private void Begin(ref int count, int target, int start, bool clear, int area)
    {
        if (count == _passes.Length)
        {
            Array.Resize(ref _passes, _passes.Length * 2);
        }

        _passes[count++] = new Pass
        {
            Target = target,
            Start = start,
            End = start,
            Clear = clear,
            Area = area,
            Backdrop = -1,
        };
    }

    /// <summary>
    /// A layer's area in the target's pixels, from its composite quad's bounds: what its pass clears and draws.
    /// </summary>
    private void LayerScissor(
        in QuadPrimitive composite, float scale, out uint x, out uint y, out uint width, out uint height)
    {
        float x0 = MathF.Floor((composite.Bounds.X * scale) + Origin), y0 = MathF.Floor(
            (composite.Bounds.Y * scale) + Origin);
        float x1 = MathF.Ceiling(((composite.Bounds.X + composite.Bounds.Z) * scale) + Origin);
        float y1 = MathF.Ceiling(((composite.Bounds.Y + composite.Bounds.W) * scale) + Origin);
        x0 = Math.Clamp(x0, 0, _width);
        y0 = Math.Clamp(y0, 0, _height);
        x1 = Math.Clamp(x1, x0, _width);
        y1 = Math.Clamp(y1, y0, _height);
        x = (uint)x0;
        y = (uint)y0;
        width = (uint)(x1 - x0);
        height = (uint)(y1 - y0);
    }
}
