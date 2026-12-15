using GpuCs.Scene;

namespace GpuCs.Graphics.D3D11;

// Layers. A group the scene fades as one (Scene.Layers) is drawn into a texture of the window's size,
// the texture of its depth, and the quad after it (QuadPrimitive.KindLayer) draws that texture at the
// group's opacity into what is drawn around it. Only the group's own area is cleared and drawn (scissor).
public sealed partial class D3D11Renderer
{
    private const int LayerDepths = Scene.Scene.MaxLayerDepth;

    private struct Pass
    {
        public int Target;   // 0: main target; d: layer texture of depth d
        public int Start, End;
        public bool Clear;
        public int Area;     // composite quad index for layer scissor (-1 for main target)
        public int Backdrop; // glass segment to capture after the pass, or -1
    }

    private struct OpenLayer
    {
        public int End;
    }

    private readonly Texture?[] _layerTextures = new Texture?[LayerDepths + 1];
    private uint _layerWidth, _layerHeight;
    private int _layerDepths;
    private Texture? _noLayerTexture;
    private nint _clearVertex, _clearPixel;
    private Pass[] _passes = new Pass[8];
    private LayerSpan[] _layerOrder = new LayerSpan[8];
    private readonly OpenLayer[] _openLayers = new OpenLayer[LayerDepths + 1];

    public int LastLayers { get; private set; }
    public int LastPasses { get; private set; }

    private void CreateLayerBasics()
    {
        _noLayerTexture = CreateTexture2D(1, 1, 1, _format, target: false);
        _clearVertex = CreateShader("clear.vert", vertex: true);
        _clearPixel = CreateShader("clear.frag", vertex: false);
    }

    private void EnsureLayerTextures(int depths)
    {
        uint width = Room(_layerWidth, _width, MaxTextureSide);
        uint height = Room(_layerHeight, _height, MaxTextureSide);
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
            _layerTextures[layerDepth] = CreateTexture2D(width, height, 1, _format, target: true);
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
        Native.Release(ref _clearVertex);
        Native.Release(ref _clearPixel);
    }

    private static bool StartsAfter(in LayerSpan layer, in LayerSpan other)
        => layer.Start > other.Start || (layer.Start == other.Start && layer.End < other.End);

    private Texture LayerSource(int layerDepth)
        => layerDepth + 1 <= _layerDepths ? _layerTextures[layerDepth + 1]! : _noLayerTexture!;

    private int PlanPasses(ReadOnlySpan<QuadPrimitive> quads, ReadOnlySpan<LayerSpan> layers, int segments)
    {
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
        BeginPass(ref count, 0, 0, clear: true, area: -1);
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
                depth--;
                BeginPass(ref count, depth, position, clear: false, area: depth > 0 ? _openLayers[depth].End : -1);
            }
            else if (next == layerStart)
            {
                LayerSpan opened = _layerOrder[nextLayer++];
                depth++;
                maxDepth = Math.Max(maxDepth, depth);
                _openLayers[depth] = new OpenLayer { End = opened.End };
                BeginPass(ref count, depth, position, clear: true, area: opened.End);
            }
            else
            {
                _passes[count - 1].Backdrop = nextSegment++;
                BeginPass(ref count, 0, position, clear: false, area: -1);
            }
        }

        _passes[count - 1].End = quads.Length;
        if (maxDepth > 0)
        {
            EnsureLayerTextures(maxDepth);
        }

        return count;
    }

    private void BeginPass(ref int count, int target, int start, bool clear, int area)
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

    private void LayerScissor(
        in QuadPrimitive composite, float scale, out int x, out int y, out int width, out int height)
    {
        float x0 = MathF.Floor((composite.Bounds.X * scale) + Origin);
        float y0 = MathF.Floor((composite.Bounds.Y * scale) + Origin);
        float x1 = MathF.Ceiling(((composite.Bounds.X + composite.Bounds.Z) * scale) + Origin);
        float y1 = MathF.Ceiling(((composite.Bounds.Y + composite.Bounds.W) * scale) + Origin);
        x0 = Math.Clamp(x0, 0, _width);
        y0 = Math.Clamp(y0, 0, _height);
        x1 = Math.Clamp(x1, x0, _width);
        y1 = Math.Clamp(y1, y0, _height);
        x = (int)x0;
        y = (int)y0;
        width = (int)(x1 - x0);
        height = (int)(y1 - y0);
    }
}
