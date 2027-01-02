using System.Numerics;
using CushtyUI.Collections;

namespace CushtyUI.Scene;

/// <summary>
/// The flat, ordered list of primitives produced for one frame. Storage is reused across frames,
/// so after warm-up building a scene does not allocate.
/// </summary>
internal sealed class Scene
{
    private readonly AlignedBuffer<QuadPrimitive> _quads = new(256);
    private TransformPrimitive[] _transforms = new TransformPrimitive[16];
    private int _transformCount = 1; // 0: identity, never used by the shader
    private GlassPrimitive[] _glasses = new GlassPrimitive[4];
    private int _glassCount;
    private LiquidShape[] _liquids = new LiquidShape[8];
    private int _liquidCount;
    private LayerSpan[] _layers = new LayerSpan[8];
    private int _layerCount;
    private int _openLayers;
    private readonly RectF[] _boxes = new RectF[MaxOverlapTest];

    /// <summary>Layers nested deeper than this are drawn as before, each part at the group's opacity.</summary>
    public const int MaxLayerDepth = 4;
    /// <summary>Most layers in one frame; further groups are drawn as before.</summary>
    public const int MaxLayers = 64;
    // A group of more parts than this is taken to overlap without testing each pair.
    private const int MaxOverlapTest = 32;

    public int QuadCount { get; private set; }

    /// <summary>At least one quad needs its own texture, so the renderer must split draws at texture changes.</summary>
    public bool HasBlockImages { get; set; }

    /// <summary>
    /// Current storage, in quads. It only grows, by doubling, when a frame needs more than ever before.
    /// </summary>
    public int Capacity => _quads.Length;

    /// <summary>Times the storage grew (each one allocates once; see <see cref="Capacity"/>).</summary>
    public int Growths { get; private set; }

    public ReadOnlySpan<QuadPrimitive> Quads => _quads.AsSpan(0, QuadCount);

    // The quads added so far, to change after they're added (a shimmer's glyphs).
    internal Span<QuadPrimitive> WritableQuads => _quads.AsSpan(0, QuadCount);

    /// <summary>Transforms quads refer to by index; index 0 is the identity (no transform).</summary>
    public ReadOnlySpan<TransformPrimitive> Transforms => _transforms.AsSpan(0, _transformCount);

    /// <summary>Looks of glass quads, by <see cref="QuadPrimitive.Glass"/>.</summary>
    public ReadOnlySpan<GlassPrimitive> Glasses => _glasses.AsSpan(0, _glassCount);

    /// <summary>Shapes of liquid quads, from <see cref="QuadPrimitive.LiquidStart"/>.</summary>
    public ReadOnlySpan<LiquidShape> LiquidShapes => _liquids.AsSpan(0, _liquidCount);

    /// <summary>Groups drawn into a texture of their own and then at their opacity, in the order they ended.</summary>
    public ReadOnlySpan<LayerSpan> Layers => _layers.AsSpan(0, _layerCount);

    /// <summary>Image quads drawn by the app into their own textures, in paint order.</summary>
    public List<SurfaceDraw>? Surfaces { get; set; }

    /// <summary>
    /// Where the system draws in the scene's place (a web page), in the order they're drawn; null until the first.
    /// </summary>
    public SceneHoles? Holes { get; set; }

    /// <summary>How many of <see cref="Holes"/> are this frame's.</summary>
    public int HoleCount { get; internal set; }

    internal int LastHole; // the quad the last of this frame's holes is drawn under

    /// <summary>Stamped on every quad <see cref="AddQuad"/> returns (an index into <see cref="Transforms"/>).</summary>
    public int CurrentTransform { get; set; }

    /// <summary>Stamped on every quad <see cref="AddQuad"/> returns: the rounding of its clip's corners.</summary>
    public Vector4 CurrentClipRadii { get; set; }

    public void Clear()
    {
        QuadCount = 0;
        HasBlockImages = false;
        _transformCount = 1;
        _glassCount = 0;
        _liquidCount = 0;
        _layerCount = 0;
        _openLayers = 0;
        Surfaces?.Clear();
        HoleCount = 0;
        CurrentTransform = 0;
        CurrentClipRadii = default;
    }

    /// <summary>Adds a transform and returns its index.</summary>
    public int AddTransform(in TransformPrimitive transform)
    {
        if (_transformCount == _transforms.Length)
        {
            Array.Resize(ref _transforms, _transforms.Length * 2);
            Growths++;
        }

        _transforms[_transformCount] = transform;
        return _transformCount++;
    }

    /// <summary>Adds a glass look and returns its index.</summary>
    public int AddGlass(in GlassPrimitive glass)
    {
        if (_glassCount == _glasses.Length)
        {
            Array.Resize(ref _glasses, _glasses.Length * 2);
            Growths++;
        }

        _glasses[_glassCount] = glass;
        return _glassCount++;
    }

    /// <summary>Adds a liquid shape and returns its index.</summary>
    public int AddLiquid(in LiquidShape shape)
    {
        if (_liquidCount == _liquids.Length)
        {
            Array.Resize(ref _liquids, _liquids.Length * 2);
            Growths++;
        }

        _liquids[_liquidCount] = shape;
        return _liquidCount++;
    }

    /// <summary>
    /// Starts a group that <see cref="EndLayer"/> fades as one, as CSS's opacity does: what is added until then is
    /// drawn at its own opacity relative to the group's. Returns the token to end it with.
    /// </summary>
    public int BeginLayer()
    {
        _openLayers++;
        return QuadCount;
    }

    /// <summary>
    /// Ends the group <see cref="BeginLayer"/> started and fades it to <paramref name="opacity"/>. Where its parts
    /// overlap, they are drawn into a layer of their own and the layer is drawn once at <paramref name="opacity"/>
    /// (a <see cref="QuadPrimitive.KindLayer"/> quad), so nothing in it shows through what it covers. Where they don't,
    /// or the group holds glass (which reads what is drawn under it), or layers run too deep or too many, each part
    /// is drawn at <paramref name="opacity"/> times its own, which is the same picture where nothing overlaps.
    /// Returns whether it made a layer.
    /// </summary>
    public bool EndLayer(int start, float opacity)
    {
        _openLayers--;
        if (QuadCount <= start)
        {
            return false;
        }
        // Layers already ended inside this one draw as one part each, their composite quad. They are the last ones
        // recorded; those not inside another of them, in start order, are what this group skips over.
        int outer = OutermostSince(start);
        // A hole in the group (a web page) is drawn between the window's layers, which a layer of its own can't be
        // split across: what's drawn after it, over the page, would go under it. Its parts are each faded instead.
        bool holed = HoleCount > 0 && LastHole >= start;
        if (opacity < 1 && _openLayers < MaxLayerDepth && _layerCount < MaxLayers && !holed
            && Bounds(start, outer, out RectF box, out bool overlap) && overlap)
        {
            int composite = QuadCount;
            ref QuadPrimitive quad = ref AddQuad();
            quad.Bounds = new Vector4(box.X, box.Y, box.Width, box.Height);
            quad.Clip = quad.Bounds;
            quad.Transform = 0;
            quad.ClipRadii = default;
            quad.Opacity = opacity;
            quad.Kind = QuadPrimitive.KindLayer;
            if (_layerCount == _layers.Length)
            {
                Array.Resize(ref _layers, _layers.Length * 2);
                Growths++;
            }

            _layers[_layerCount++] = new LayerSpan(start, composite);
            return true;
        }

        int nested = 0;
        for (int i = start; i < QuadCount; i++)
        {
            // What a nested layer drew into its texture keeps its opacity: its composite quad takes this group's.
            if (nested < outer && i == _layers[_outer[nested]].Start)
            {
                i = _layers[_outer[nested++]].End;
            }

            _quads[i].Opacity *= opacity;
        }

        return false;
    }

    private readonly int[] _outer = new int[MaxLayers];

    // Fills _outer with the layers starting at or after `start` that aren't inside another of them, in start order.
    private int OutermostSince(int start)
    {
        int first = _layerCount;
        while (first > 0 && _layers[first - 1].Start >= start)
        {
            first--;
        }

        int count = 0;
        // Recorded in end order: a layer's own nested layers come before it, so going backwards an outermost layer
        // is met before what it holds, and starts before the last outermost one found.
        int lastStart = int.MaxValue;
        for (int j = _layerCount - 1; j >= first; j--)
        {
            if (_layers[j].End >= lastStart)
            {
                continue; // inside the one found before
            }

            _outer[count++] = j;
            lastStart = _layers[j].Start;
        }

        Array.Reverse(_outer, 0, count);
        return count;
    }

    /// <summary>
    /// The window area quads from <paramref name="start"/> draw in (logical px, with a pixel for anti-aliasing), and
    /// whether two parts of the group overlap; false when it holds glass or draws nothing.
    /// </summary>
    private bool Bounds(int start, int outer, out RectF box, out bool overlap)
    {
        box = default;
        overlap = false;
        bool any = false;
        int parts = 0, nested = 0;
        for (int i = start; i < QuadCount; i++)
        {
            if (nested < outer && i == _layers[_outer[nested]].Start)
            {
                i = _layers[_outer[nested++]].End;
            }

            ref QuadPrimitive quad = ref _quads[i];
            if (quad.IsGlass)
            {
                return false;
            }
            // Parts that only touch don't overlap: the overlap test takes their boxes as drawn, without the pixel
            // the bounds keep for anti-aliasing.
            RectF part = ScreenBox(in quad, 0);
            if (part.IsEmpty)
            {
                continue;
            }

            RectF drawn = ScreenBox(in quad, 1);
            box = any ? box.Union(drawn) : drawn;
            any = true;
            if (overlap)
            {
                continue;
            }

            if (parts == MaxOverlapTest)
            {
                overlap = true;
                continue;
            }

            for (int j = 0; j < parts && !overlap; j++)
            {
                overlap = _boxes[j].Intersects(part);
            }

            _boxes[parts++] = part;
        }

        if (!any)
        {
            return false;
        }

        float x0 = MathF.Floor(box.X) - 1, y0 = MathF.Floor(box.Y) - 1;
        box = new RectF(x0, y0, MathF.Ceiling(box.Right) + 1 - x0, MathF.Ceiling(box.Bottom) + 1 - y0);
        return true;
    }

    /// <summary>
    /// Where a quad draws, in window coordinates (logical px): its bounds and what its kind draws past them, and
    /// <paramref name="pad"/> round that, cut to its clip.
    /// </summary>
    public RectF ScreenBox(in QuadPrimitive quad, float pad)
    {
        var box = new RectF(quad.Bounds.X, quad.Bounds.Y, quad.Bounds.Z, quad.Bounds.W);
        float drawnPast = quad.Kind switch
        {
            QuadPrimitive.KindShadow => 3 * quad.BorderWidth,
            QuadPrimitive.KindPlot => quad.BorderWidth,
            _ => 0,
        };
        float reach = pad + drawnPast;
        box = new RectF(box.X - reach, box.Y - reach, box.Width + (2 * reach), box.Height + (2 * reach));
        if (quad.Kind == QuadPrimitive.KindPlot)
        {
            // A segment's ends and the area under it are in CornerRadii, Glass and GlyphScale, not its bounds.
            float x0 = MathF.Min(quad.CornerRadii.X, quad.CornerRadii.Z);
            float x1 = MathF.Max(quad.CornerRadii.X, quad.CornerRadii.Z);
            float y0 = MathF.Min(MathF.Min(quad.CornerRadii.Y, quad.CornerRadii.W), quad.GlyphScale);
            float y1 = MathF.Max(MathF.Max(quad.CornerRadii.Y, quad.CornerRadii.W), quad.Glass);
            box = box.Union(new RectF(x0 - reach, y0 - reach, x1 - x0 + (2 * reach), y1 - y0 + (2 * reach)));
        }

        box = box.Intersect(new RectF(quad.Clip.X, quad.Clip.Y, quad.Clip.Z, quad.Clip.W));
        if (box.IsEmpty || quad.Transform == 0)
        {
            return box;
        }

        ref TransformPrimitive transform = ref _transforms[(int)quad.Transform];
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        for (int corner = 0; corner < 4; corner++)
        {
            float x = (corner & 1) == 0 ? box.X : box.Right;
            float y = (corner & 2) == 0 ? box.Y : box.Bottom;
            float sx = (x * transform.Linear.X) + (y * transform.Linear.Z) + transform.Translation.X;
            float sy = (x * transform.Linear.Y) + (y * transform.Linear.W) + transform.Translation.Y;
            minX = MathF.Min(minX, sx);
            maxX = MathF.Max(maxX, sx);
            minY = MathF.Min(minY, sy);
            maxY = MathF.Max(maxY, sy);
        }

        var screenClip = new RectF(
            transform.ScreenClip.X, transform.ScreenClip.Y, transform.ScreenClip.Z, transform.ScreenClip.W);
        return new RectF(minX, minY, maxX - minX, maxY - minY).Intersect(screenClip);
    }

    /// <summary>
    /// Room for this many quads after those there are, for a run of them alike: <see cref="Took"/> says how many were
    /// written. Each is to be written whole, as it holds another frame's.
    /// </summary>
    public Span<QuadPrimitive> RoomFor(int count)
    {
        if (QuadCount + count > _quads.Length)
        {
            _quads.Resize(Math.Max(_quads.Length * 2, QuadCount + count));
            Growths++;
        }

        return _quads.AsSpan(QuadCount, count);
    }

    /// <summary>The first <paramref name="count"/> quads of the room given are the scene's.</summary>
    public void Took(int count) => QuadCount += count;

    public ref QuadPrimitive AddQuad()
    {
        if (QuadCount == _quads.Length)
        {
            _quads.Resize(_quads.Length * 2);
            Growths++;
        }

        ref QuadPrimitive quad = ref _quads[QuadCount++];
        quad = default;
        quad.Transform = CurrentTransform;
        quad.ClipRadii = CurrentClipRadii;
        return ref quad;
    }
}

/// <summary>A group drawn into a texture of its own: quads [<see cref="Start"/>, <see cref="End"/>) draw into it, and
/// quad <see cref="End"/> (<see cref="QuadPrimitive.KindLayer"/>) draws it.</summary>
internal readonly record struct LayerSpan(int Start, int End);
