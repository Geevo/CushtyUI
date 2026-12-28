using System.Numerics;
using System.Runtime.InteropServices;
using CushtyUI.Scene;

namespace CushtyUI.Rendering;

/// <summary>
/// What a renderer draws in a frame, worked out from its scene before any GPU call, so each graphics API's renderer
/// draws the same one: the passes layers and glass cut the quads into, the part of the window each piece of glass
/// shows blurred, and which of those are as they were last frame and needn't be blurred again. Steady frames allocate
/// nothing.
/// </summary>
internal sealed class FramePlan
{
    public const int MaxLayerDepths = Scene.Scene.MaxLayerDepth;
    public const int BackdropLayers = 4;
    public const int PassesPerSegment = 3;
    private const int MaxSegments = 32;
    private const int MaxBlurRadius = 48;

    /// <summary>Quads drawn into one target, then the glass to blur for, if any.</summary>
    public struct Pass
    {
        public int Target;   // 0: main target; d: layer texture of depth d
        public int Start, End;
        public int Surface;  // 1 + the index in Scene.Surfaces, or 0 to sample the image atlas
        public bool Clear;
        public int Area;     // composite quad index for layer scissor (-1 for main target)
        public int Backdrop; // glass segment to capture after the pass, or -1
    }

    /// <summary>One draw of the blur: what blur.hlsl reads, laid out as it does.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct BlurPass
    {
        public float InverseSourceWidth, InverseSourceHeight, DirX, DirY, Sigma, Radius, MaxU, MaxV;
    }

    /// <summary>Glass with nothing drawn between its pieces, blurred for together.</summary>
    public struct Segment
    {
        public int Start;
        public float X0, Y0, X1, Y1;
        public float Sigma;
        public float Depth;
        public int Layer;
        public bool Reused;
        public Regions Regions;
    }

    /// <summary>What a segment's blur reads and writes, in half-size texels.</summary>
    public struct Regions
    {
        public int WrittenX0, WrittenY0, WrittenX1, WrittenY1;
        public int ReadX0, ReadY0, ReadX1, ReadY1;
        public float BlurSigma;
        public int Radius;
    }

    private GlassPrimitive[] _glassUpload = new GlassPrimitive[4];
    private readonly BlurPass[] _blurPasses = new BlurPass[MaxSegments * PassesPerSegment];
    private readonly Segment[] _segments = new Segment[MaxSegments];
    private readonly ulong[] _layerHash = new ulong[BackdropLayers];    // of what its segment's blur read
    private readonly ulong[] _layerContent = new ulong[BackdropLayers]; // of all there was behind, when it was blurred
    private readonly Regions[] _layerArea = new Regions[BackdropLayers]; // the part of the window it holds blurred
    private readonly bool[] _layerValid = new bool[BackdropLayers];
    private Pass[] _passes = new Pass[8];
    private LayerSpan[] _layerOrder = new LayerSpan[8];
    private readonly int[] _openLayers = new int[MaxLayerDepths + 1]; // where the open layer at each depth ends
    private int _glassCount;
    private uint _pixelWidth, _pixelHeight;
    private float _scale, _origin;

    /// <summary>The size of the textures that follow the window's, told of it at each frame.</summary>
    public WindowRoom Room { get; } = new();

    public int PassCount { get; private set; }
    public int LayerDepths { get; private set; }
    public int SegmentCount { get; private set; }

    /// <summary>The segments whose blur is drawn this frame. With one, the main target is read, so can't be a
    /// swapchain's texture.</summary>
    public int Blurs { get; private set; }

    /// <summary>
    /// The first quad drawn: 0, or the glass that covers the window when its blur is reused, as nothing before it is
    /// seen or read then.
    /// </summary>
    public int FirstDrawn { get; private set; }

    /// <summary>The scene's glass, each told the backdrop layer it shows.</summary>
    public ReadOnlySpan<GlassPrimitive> Glasses => _glassUpload.AsSpan(0, _glassCount);

    public ref readonly Pass PassAt(int index) => ref _passes[index];

    public ref readonly Segment SegmentAt(int index) => ref _segments[index];

    public BlurPass BlurPassAt(int segment, int pass) => _blurPasses[(segment * PassesPerSegment) + pass];

    /// <summary>The backdrop textures are new, so nothing blurred before can be shown again.</summary>
    public void ForgetBackdrops() => Array.Clear(_layerValid);

    /// <summary>
    /// Plans a frame. The backdrop textures are made first, as new ones mean <see cref="ForgetBackdrops"/>.
    /// <paramref name="atlasVersions"/> changes when a glyph or image may have moved.
    /// </summary>
    public void Make(
        Scene.Scene scene, ColorF clear, float scale, float origin, uint pixelWidth, uint pixelHeight,
        ulong atlasVersions)
    {
        _scale = scale;
        _origin = origin;
        _pixelWidth = pixelWidth;
        _pixelHeight = pixelHeight;
        Blurs = 0;
        SegmentCount = 0;
        ReadOnlySpan<QuadPrimitive> quads = scene.Quads;
        TakeGlasses(quads.Length > 0 ? scene.Glasses : default);
        if (_glassCount > 0)
        {
            SegmentCount = PlanBackdrops(quads, scene.Transforms, scene.Glasses);
        }

        for (int index = 0; index < SegmentCount; index++)
        {
            ref Segment segment = ref _segments[index];
            segment.Regions = RegionsOf(segment);
            PlanBlur(scene, ref segment, clear, atlasVersions);
            if (!segment.Reused)
            {
                Blurs++;
            }
        }

        FirstDrawn = scene.HoleCount > 0 ? 0 : CoveringGlass(quads, scene.Layers, clear);
        PlanPasses(quads, scene.Layers, scene.Surfaces);
    }

    // Glass moving or growing over what holds still is blurred for once: the second frame of it blurs the whole
    // window, and the frames after show that. A small piece keeps to its own part, which costs less than the window.
    private void PlanBlur(Scene.Scene scene, ref Segment segment, ColorF clear, ulong atlasVersions)
    {
        int layer = segment.Layer;
        ulong hash = BackdropHash(
            scene.Quads, scene.Transforms, scene.LiquidShapes, segment, segment.Regions, clear, atlasVersions);
        segment.Reused = _layerValid[layer] && _layerHash[layer] == hash;
        if (segment.Reused)
        {
            return;
        }

        Regions window = WholeWindow(segment.Regions);
        ulong content = BackdropHash(
            scene.Quads, scene.Transforms, scene.LiquidShapes, segment, window, clear, atlasVersions);
        bool still = _layerValid[layer] && _layerContent[layer] == content;
        segment.Reused = still && Holds(_layerArea[layer], segment.Regions);
        if (!segment.Reused)
        {
            const int LargeShare = 4; // a quarter of the window
            if (still && AreaOf(segment.Regions) * LargeShare >= AreaOf(window))
            {
                segment.Regions = window;
            }

            _layerArea[layer] = segment.Regions;
            _layerContent[layer] = content;
        }

        _layerHash[layer] = hash;
        _layerValid[layer] = true;
    }

    private Regions WholeWindow(Regions regions)
    {
        (regions.WrittenX0, regions.WrittenY0, regions.ReadX0, regions.ReadY0) = (0, 0, 0, 0);
        regions.WrittenX1 = regions.ReadX1 = (int)Half(_pixelWidth);
        regions.WrittenY1 = regions.ReadY1 = (int)Half(_pixelHeight);
        return regions;
    }

    private static bool Holds(in Regions area, in Regions part) =>
        area.WrittenX0 <= part.WrittenX0 && area.WrittenY0 <= part.WrittenY0
            && area.WrittenX1 >= part.WrittenX1 && area.WrittenY1 >= part.WrittenY1;

    private static long AreaOf(in Regions regions) =>
        (long)(regions.WrittenX1 - regions.WrittenX0) * (regions.WrittenY1 - regions.WrittenY0);

    // The first glass, if it hides all that's before it: solid, over the whole window, and showing a blur made earlier.
    private int CoveringGlass(ReadOnlySpan<QuadPrimitive> quads, ReadOnlySpan<LayerSpan> layers, ColorF clear)
    {
        if (SegmentCount == 0 || !_segments[0].Reused || clear.A < 1)
        {
            return 0;
        }

        int index = _segments[0].Start;
        ref readonly QuadPrimitive glass = ref quads[index];
        bool solid = glass.Kind == QuadPrimitive.KindGlass && glass.Transform == 0 && glass.Opacity >= 1;
        if (!solid || !CoversWindow(glass.Bounds, glass.CornerRadii) || !CoversWindow(glass.Clip, glass.ClipRadii))
        {
            return 0;
        }

        foreach (ref readonly LayerSpan layer in layers)
        {
            if (layer.Start <= index && layer.End >= index)
            {
                return 0;
            }
        }

        return index;
    }

    private bool CoversWindow(Vector4 box, Vector4 radii)
    {
        const float CornerCut = 0.2929f; // how far in from its box's corner a round one starts, for each px of radius
        float cut = CornerCut * MathF.Max(MathF.Max(radii.X, radii.Y), MathF.Max(radii.Z, radii.W));
        float left = -_origin / _scale, top = -_origin / _scale;
        float right = (_pixelWidth - _origin) / _scale, bottom = (_pixelHeight - _origin) / _scale;
        return box.X + cut <= left && box.Y + cut <= top
            && box.X + box.Z - cut >= right && box.Y + box.W - cut >= bottom;
    }

    private void TakeGlasses(ReadOnlySpan<GlassPrimitive> glasses)
    {
        _glassCount = glasses.Length;
        if (_glassUpload.Length < glasses.Length)
        {
            Array.Resize(ref _glassUpload, Math.Max(glasses.Length, _glassUpload.Length * 2));
        }

        glasses.CopyTo(_glassUpload);
        foreach (ref GlassPrimitive glass in _glassUpload.AsSpan(0, glasses.Length))
        {
            glass.Look.Z = -1;
        }
    }

    /// <summary>
    /// Fills in the blurs' draws, once the sizes of the textures they read are known: the main target's and the
    /// backdrops' before halving.
    /// </summary>
    public void PrepareBlurs(uint sourceWidth, uint sourceHeight, uint backdropWidth, uint backdropHeight)
    {
        uint halfWidth = Half(backdropWidth);
        uint halfHeight = Half(backdropHeight);
        uint usedWidth = Half(_pixelWidth);
        uint usedHeight = Half(_pixelHeight);
        for (int index = 0; index < SegmentCount; index++)
        {
            if (_segments[index].Reused)
            {
                continue;
            }

            Regions regions = _segments[index].Regions;
            int firstPass = index * PassesPerSegment;
            SetBlurPass(firstPass + 0, sourceWidth, sourceHeight, _pixelWidth, _pixelHeight, 0, 0, 0, 0);
            SetBlurPass(
                firstPass + 1, halfWidth, halfHeight, usedWidth, usedHeight, 1, 0, regions.BlurSigma, regions.Radius);
            SetBlurPass(
                firstPass + 2, halfWidth, halfHeight, usedWidth, usedHeight, 0, 1, regions.BlurSigma, regions.Radius);
        }
    }

    public static uint Half(uint size) => (size + 1) / 2;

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

    private Regions RegionsOf(in Segment segment)
    {
        int texelsWide = (int)Half(_pixelWidth), texelsHigh = (int)Half(_pixelHeight);
        Regions regions;
        regions.BlurSigma = MathF.Max(0.75f, segment.Sigma * _scale / 2);
        regions.Radius = Math.Min(MaxBlurRadius, (int)MathF.Ceiling(3 * regions.BlurSigma));
        if ((regions.Radius & 1) != 0)
        {
            regions.Radius++;
        }

        float pad = (MathF.Max(0, segment.Depth) * _scale / 2) + 1;
        regions.WrittenX0 = Math.Clamp((int)MathF.Floor((((segment.X0 * _scale) + _origin) / 2) - pad), 0, texelsWide);
        regions.WrittenY0 = Math.Clamp((int)MathF.Floor((((segment.Y0 * _scale) + _origin) / 2) - pad), 0, texelsHigh);
        regions.WrittenX1 = Math.Clamp(
            (int)MathF.Ceiling((((segment.X1 * _scale) + _origin) / 2) + pad), 0, texelsWide);
        regions.WrittenY1 = Math.Clamp(
            (int)MathF.Ceiling((((segment.Y1 * _scale) + _origin) / 2) + pad), 0, texelsHigh);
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
        ReadOnlySpan<LiquidShape> liquids, in Segment segment, in Regions regions,
        ColorF clear, ulong atlasVersions)
    {
        float x0 = ((regions.ReadX0 * 2) - _origin) / _scale;
        float y0 = ((regions.ReadY0 * 2) - _origin) / _scale;
        float x1 = ((regions.ReadX1 * 2) - _origin) / _scale;
        float y1 = ((regions.ReadY1 * 2) - _origin) / _scale;
        ulong hash = Mix(0xCBF29CE484222325UL, ((ulong)(uint)regions.WrittenX0 << 32) | (uint)regions.WrittenY0);
        hash = Mix(hash, ((ulong)(uint)regions.WrittenX1 << 32) | (uint)regions.WrittenY1);
        ulong readRegion = ((ulong)(uint)regions.ReadX0 << 48) ^ ((ulong)(uint)regions.ReadY0 << 32)
            ^ ((ulong)(uint)regions.ReadX1 << 16) ^ (uint)regions.ReadY1;
        hash = Mix(hash, readRegion);
        ulong sigmaBits = BitConverter.SingleToUInt32Bits(regions.BlurSigma);
        hash = Mix(hash, (sigmaBits << 32) | BitConverter.SingleToUInt32Bits(_scale));
        hash = Mix(
            hash, ((ulong)BitConverter.SingleToUInt32Bits(clear.R) << 32) | BitConverter.SingleToUInt32Bits(clear.G));
        hash = Mix(
            hash, ((ulong)BitConverter.SingleToUInt32Bits(clear.B) << 32) | BitConverter.SingleToUInt32Bits(clear.A));
        hash = Mix(hash, atlasVersions);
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

    private static bool StartsAfter(in LayerSpan layer, in LayerSpan other)
        => layer.Start > other.Start || (layer.Start == other.Start && layer.End < other.End);

    private void PlanPasses(
        ReadOnlySpan<QuadPrimitive> quads, ReadOnlySpan<LayerSpan> layers, List<SurfaceDraw>? surfaces)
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

        int count = 0, depth = 0, maxDepth = 0, position = FirstDrawn, nextLayer = 0, nextSegment = 0;
        while (nextLayer < layerCount && _layerOrder[nextLayer].Start < FirstDrawn)
        {
            nextLayer++;
        }

        int surface = 0;
        BeginPass(ref count, 0, position, clear: true, area: -1);
        while (true)
        {
            int layerStart = nextLayer < layerCount ? _layerOrder[nextLayer].Start : int.MaxValue;
            int layerEnd = depth > 0 ? _openLayers[depth] : int.MaxValue;
            int glass = depth == 0 && nextSegment < SegmentCount ? _segments[nextSegment].Start : int.MaxValue;
            int next = Math.Min(layerStart, Math.Min(layerEnd, glass));
            if (next == int.MaxValue)
            {
                break;
            }

            EndPass(ref count, next, surfaces, ref surface);
            position = next;
            if (next == layerEnd)
            {
                depth--;
                BeginPass(ref count, depth, position, clear: false, area: depth > 0 ? _openLayers[depth] : -1);
            }
            else if (next == layerStart)
            {
                LayerSpan opened = _layerOrder[nextLayer++];
                depth++;
                maxDepth = Math.Max(maxDepth, depth);
                _openLayers[depth] = opened.End;
                BeginPass(ref count, depth, position, clear: true, area: opened.End);
            }
            else
            {
                _passes[count - 1].Backdrop = nextSegment++;
                BeginPass(ref count, 0, position, clear: false, area: -1);
            }
        }

        EndPass(ref count, quads.Length, surfaces, ref surface);
        PassCount = count;
        LayerDepths = maxDepth;
    }

    // Each surface reads its own texture in the image slot. Split only the affected pass, keeping its clear
    // on the first part and any backdrop capture on the last. All parts use the same layer and scissor.
    private void EndPass(ref int count, int end, List<SurfaceDraw>? surfaces, ref int surface)
    {
        while (surfaces != null && surface < surfaces.Count && surfaces[surface].Quad < end)
        {
            int index = surfaces[surface++].Quad;
            Pass pass = _passes[count - 1];
            if (index < pass.Start)
            {
                continue; // skipped under covering glass
            }

            if (index > pass.Start)
            {
                _passes[count - 1].End = index;
                BeginPass(ref count, pass.Target, index, false, pass.Area);
            }

            _passes[count - 1].Surface = surface;
            _passes[count - 1].End = index + 1;
            if (index + 1 < end)
            {
                BeginPass(ref count, pass.Target, index + 1, false, pass.Area);
            }
        }

        _passes[count - 1].End = end;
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

    public void LayerScissor(
        in QuadPrimitive composite, out int x, out int y, out int width, out int height)
    {
        float x0 = MathF.Floor((composite.Bounds.X * _scale) + _origin);
        float y0 = MathF.Floor((composite.Bounds.Y * _scale) + _origin);
        float x1 = MathF.Ceiling(((composite.Bounds.X + composite.Bounds.Z) * _scale) + _origin);
        float y1 = MathF.Ceiling(((composite.Bounds.Y + composite.Bounds.W) * _scale) + _origin);
        x0 = Math.Clamp(x0, 0, _pixelWidth);
        y0 = Math.Clamp(y0, 0, _pixelHeight);
        x1 = Math.Clamp(x1, x0, _pixelWidth);
        y1 = Math.Clamp(y1, y0, _pixelHeight);
        x = (int)x0;
        y = (int)y0;
        width = (int)(x1 - x0);
        height = (int)(y1 - y0);
    }
}
