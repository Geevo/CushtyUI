using System.Numerics;
using CushtyUI.Motion;
using CushtyUI.Scene;
using CushtyUI.Text;
using Channel = CushtyUI.Compositing.VisualChannels.Channel;
using Reading = CushtyUI.Compositing.VisualChannels.Reading;

namespace CushtyUI.Compositing;

// A text's glyphs into the scene: clipped to what shows, snapped to pixels at rest, moved or scaled with a
// transform, drawn from size buckets while the font size moves.
internal sealed partial class Compositor
{
    // A field's line numbers, the end of its run: down with its scroll, held still across it, in the clip its text has
    // before it is kept out of their gutter.
    private int EmitPinnedGlyphs(
        Scene.Scene scene,
        ref Visual visual,
        ref Frame frame,
        float opacity,
        float scale,
        double time,
        RectF box,
        RectF textClip)
    {
        ref Detail detail = ref _details[visual.Detail];
        RectF scrolled = frame.Rect, clipped = _textClip;
        Vector2 carry = frame.ChildCarry;
        frame.Rect = new RectF(box.X, scrolled.Y, scrolled.Width, scrolled.Height);
        _textClip = textClip;
        frame.ChildCarry.X -= detail.ScrollCarry.X;
        int from = Math.Max(0, visual.GlyphFill - detail.PinnedGlyphs);
        int emitted = EmitGlyphs(scene, ref visual, ref frame, opacity, scale, time, from, visual.GlyphFill);
        frame.Rect = scrolled;
        _textClip = clipped;
        frame.ChildCarry = carry;
        return emitted;
    }

    private static RectF ClipLeft(RectF clip, float left)
    {
        float from = MathF.Max(clip.X, left);
        return new RectF(from, clip.Y, MathF.Max(0, clip.Right - from), clip.Height);
    }

    private int EmitGlyphs(
        Scene.Scene scene,
        ref Visual visual,
        ref Frame frame,
        float opacity,
        float scale,
        double time,
        int from = 0,
        int to = -1)
    {
        int start = scene.QuadCount;
        int emitted = EmitGlyphRun(scene, ref visual, ref frame, opacity, scale, time, from, to);
        bool shimmers = visual.Xf != 0
            && _xforms[visual.Xf].Loop == LoopKind.Shimmer
            && _xforms[visual.Xf].LoopPeriod > 0;
        if (shimmers)
        {
            Shimmer(scene.WritableQuads[start..], visual.FontSize, _xforms[visual.Xf], time);
        }

        return emitted;
    }

    // A light 4 em wide crossing the words once a period, from wholly before the first glyph to wholly past the last
    // (not the text's box, which may be wider): each glyph is faded to the rest's level by how far its middle is from
    // the light's, smoothly to none at the light's edge.
    private static void Shimmer(Span<QuadPrimitive> glyphs, float fontSize, in Xform xform, double time)
    {
        float start = float.MaxValue, end = float.MinValue;
        foreach (ref readonly QuadPrimitive glyph in glyphs)
        {
            if (IsGlyph(glyph))
            {
                start = MathF.Min(start, glyph.Bounds.X);
                end = MathF.Max(end, glyph.Bounds.X + glyph.Bounds.Z);
            }
        }

        float rest = xform.LoopFrom > 0 ? xform.LoopFrom : 0.45f;
        float reach = MathF.Max(fontSize * 2, 12);
        double cycles = time / xform.LoopPeriod;
        float phase = (float)(cycles - Math.Floor(cycles));
        float light = start - reach + (phase * (end - start + (reach * 2)));
        foreach (ref QuadPrimitive glyph in glyphs)
        {
            if (!IsGlyph(glyph))
            {
                continue;
            }

            float distance = MathF.Abs(glyph.Bounds.X + (glyph.Bounds.Z / 2) - light) / reach;
            float lit = distance < 1 ? 0.5f * (1 + MathF.Cos(distance * MathF.PI)) : 0;
            glyph.Opacity *= rest + ((1 - rest) * lit);
        }
    }

    // A glyph's own colour where it has one (a text field's coloured ranges, its line numbers), as opaque as the
    // visual's text colour is.
    private static Vector4 InkOf(in PlacedGlyph glyph, Vector4 color)
    {
        if (glyph.Ink == 0)
        {
            return color;
        }

        return InkColor(glyph.Ink - 1, color.W);
    }

    // A colour sent as 0xRRGGBB, as opaque as alpha.
    private static Vector4 InkColor(uint rgb, float alpha) =>
        new(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, alpha);

    private static bool IsGlyph(in QuadPrimitive quad) =>
        quad.Kind is QuadPrimitive.KindGlyph or QuadPrimitive.KindColorGlyph;

    private int EmitGlyphRun(
        Scene.Scene scene,
        ref Visual visual,
        ref Frame frame,
        float opacity,
        float scale,
        double time,
        int from,
        int to)
    {
        Reading tracks = _tracks.Read(visual.TrackSlot);
        Vector4 color = Straight(tracks, TextRed, time);
        if (color.W <= 0)
        {
            return 0;
        }

        var font = new FontId(visual.Font);
        float pixelSize = visual.FontSize * scale;
        RectF textClip = _textClip;
        Vector4 clip = ToVector(textClip);
        if (visual.ClipText)
        {
            // The rest of this visual is clipped the same way.
            scene.CurrentClipRadii = _corners[frame.ChildClipCorners];
        }

        int end = to < 0 ? visual.GlyphFill : Math.Min(to, visual.GlyphFill);
        ReadOnlySpan<PlacedGlyph> run = _glyphs.AsSpan(visual.GlyphStart + from, Math.Max(0, end - from));
        bool sizeMoving = visual.HasSizeChange && time < _details[visual.Detail].SizeBucketUntil;
        if (frame.World != 0 && pixelSize > 0)
        {
            return EmitTransformedGlyphs(
                scene, run, ref frame, font, pixelSize, color, opacity, textClip, scale, sizeMoving);
        }

        if (sizeMoving && pixelSize > 0)
        {
            return EmitBucketedGlyphs(scene, run, ref frame, font, pixelSize, color, opacity, clip, scale);
        }
        // Still moving (a dialog growing and recentring, a row sliding to its new place): the glyphs placed as they
        // will be where it rests, snapped there, then carried the exact distance it still has to go, blended between
        // pixels as box edges are. Snapped every frame, text stepped a pixel at a time against its own box.
        Vector2 glide = Glide(tracks, time, scale, out bool gliding);
        // Its own scroll moves its text too.
        Vector2 carried = (visual.ClipText && visual.Scrollable ? frame.ChildCarry : frame.Carry) * scale;
        if (carried != Vector2.Zero)
        {
            (glide, gliding) = (glide + carried, true);
        }

        RectF clipRect = textClip;
        run = run[FirstInClip(run, frame.Rect.Y, clipRect.Y - (visual.FontSize * 2))..];
        // Lines go down the run: past the clip's foot, the rest is out of sight too.
        run = run[..FirstInClip(run, frame.Rect.Y, clipRect.Y + clipRect.Height + (visual.FontSize * 2))];
        // What a run's glyphs share, written once and copied.
        var shared = new QuadPrimitive
        {
            Background = color,
            Opacity = opacity,
            Clip = clip,
            Kind = QuadPrimitive.KindGlyph,
            GlyphScale = gliding ? 1 : 0,
            Transform = scene.CurrentTransform,
            ClipRadii = scene.CurrentClipRadii,
        };
        var origin = new Vector2(frame.Rect.X, frame.Rect.Y);
        int emitted = EmitSnapped(scene.RoomFor(run.Length), run, in shared, origin, glide, scale, font, pixelSize);
        scene.Took(emitted);
        return emitted;
    }

    // Glyphs snapped to the pixels they rest on, then moved by what they still have to go: how many had a picture.
    private int EmitSnapped(Span<QuadPrimitive> quads, ReadOnlySpan<PlacedGlyph> run, in QuadPrimitive shared,
        Vector2 origin, Vector2 glide, float scale, FontId font, float pixelSize)
    {
        GlyphCache cache = Glyphs!;
        int face = GlyphCache.PreparedFrom(font, pixelSize);
        bool gliding = shared.GlyphScale != 0;
        float inverseScale = 1 / scale;
        float line = float.NaN, baseline = 0;
        int emitted = 0;
        foreach (ref readonly PlacedGlyph glyph in run)
        {
            // The glyphs of a line share its baseline, on a whole pixel.
            if (glyph.Y != line)
            {
                line = glyph.Y;
                baseline = PixelSnap.Round(((origin.Y + line) * scale) - glide.Y);
            }

            // Pen position in physical px: integer pixel + subpixel bin horizontally, the two as one count of bins.
            int bins = PixelSnap.BinsBelow(((origin.X + glyph.X) * scale) - glide.X, GlyphCache.SubpixelBins);
            int bin = bins & (GlyphCache.SubpixelBins - 1);
            ref readonly GlyphCache.PreparedGlyph shape = ref cache.Prepared(face, font, glyph.Glyph, pixelSize, bin);
            if (shape.Texels.Z == 0)
            {
                continue;
            }

            float snappedX = (bins - bin) * (1f / GlyphCache.SubpixelBins);
            ref QuadPrimitive quad = ref quads[emitted++];
            quad = shared;
            var pen = new Vector4(snappedX + glide.X, baseline + glide.Y, 0, 0);
            quad.Bounds = (pen + shape.Box) * inverseScale;
            quad.CornerRadii = shape.Texels;
            if (!gliding)
            {
                quad.GlyphScale = shape.Scale;
            }

            if (glyph.Ink != 0)
            {
                quad.Background = InkOf(glyph, shared.Background);
            }

            if (shape.Color)
            {
                quad.Kind = QuadPrimitive.KindColorGlyph;
            }
        }

        return emitted;
    }

    // The first glyph whose baseline is at or below top, in a run whose lines go down: a long paragraph scrolled far
    // draws from the lines in its clip rather than turning each of its glyphs above into a quad clipped away. A mark
    // sits off its baseline by less than the margin the caller leaves.
    private static int FirstInClip(ReadOnlySpan<PlacedGlyph> run, float originY, float top)
    {
        int low = 0;
        int high = run.Length;
        while (low < high)
        {
            int middle = (low + high) >>> 1;
            if (originY + run[middle].Y < top)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    /// <summary>
    /// How far, in device px, a visual's own position spring still has to go to rest (zero when it isn't moving).
    /// </summary>
    private static Vector2 Glide(Reading tracks, double time, float scale, out bool gliding)
    {
        gliding = tracks.IsActive(X) || tracks.IsActive(Y);
        if (!gliding)
        {
            return default;
        }

        var distance = new Vector2(
            (float)((tracks.Value(X, time) - tracks.Target(X)) * scale),
            (float)((tracks.Value(Y, time) - tracks.Target(Y)) * scale));
        gliding = distance != Vector2.Zero;
        return distance;
    }

    /// <summary>
    /// Text under a transform. Once the transform has settled to a scale and a move it is drawn in the window,
    /// rasterized at the size it appears and snapped like other text, so it is as sharp as text laid out at that size.
    /// Otherwise (moving, or turned) it is rasterized at the size it appears (from size buckets while anything
    /// animates) and resampled through the transform.
    /// </summary>
    private int EmitTransformedGlyphs(Scene.Scene scene, ReadOnlySpan<PlacedGlyph> run, ref Frame frame, FontId font,
        float pixelSize, Vector4 color, float opacity, RectF clipRect, float scale, bool sizeAnimating)
    {
        ref World world = ref _worlds[frame.World];
        if (!sizeAnimating && SnapsToWindow(in world, out float zoom))
        {
            return EmitSnappedToWindow(
                scene, run, ref frame, in world, font, pixelSize, zoom, color, opacity, clipRect, scale);
        }

        if (!sizeAnimating && NearRest(frame.World))
        {
            return EmitNearRest(scene, run, ref frame, font, pixelSize, color, opacity, clipRect, scale);
        }

        float raster = pixelSize * WorldScale(frame.World);
        if (!world.Settled || sizeAnimating)
        {
            raster = SizeBucket(raster);
        }

        return EmitResampled(scene, run, ref frame, font, pixelSize, raster, color, opacity, clipRect, scale);
    }

    // Settled to a scale and a move: drawn in the window at the size it appears, snapped like other text.
    private int EmitSnappedToWindow(Scene.Scene scene, ReadOnlySpan<PlacedGlyph> run, ref Frame frame, in World world,
        FontId font, float pixelSize, float zoom, Vector4 color, float opacity, RectF clipRect, float scale)
    {
        GlyphCache cache = Glyphs!;
        int emitted = 0;
        Vector4 screenClip = ToVector(Bounds(world.Matrix, clipRect).Intersect(world.ScreenClip));
        float size = pixelSize * zoom, inv = 1 / scale;
        // A move still moving: the glyphs placed as they will be where the move started from (snapped there),
        // then carried the exact distance it has gone, blended between pixels as box edges are. So the slow end
        // of a slide glides rather than stepping a pixel at a time, and lands on the same pixels it settles on.
        bool glide = !world.Settled;
        Vector2 move = new Vector2(world.Matrix.M31, world.Matrix.M32) * scale; // a move alone: see SnapsToWindow
        Vector2 carried = frame.Carry * (scale * zoom); // scrolling inside the transform: as in EmitGlyphs
        scene.CurrentTransform = 0;
        foreach (ref readonly PlacedGlyph glyph in run)
        {
            var pen = new Vector2(frame.Rect.X + glyph.X, frame.Rect.Y + glyph.Y);
            pen = ((glide ? pen : Vector2.Transform(pen, world.Matrix)) * scale) - carried;
            float baseline = PixelSnap.Round(pen.Y) + carried.Y;
            float snappedX = PixelSnap.Floor(pen.X);
            int bin = Math.Min(
                GlyphCache.SubpixelBins - 1, (int)((pen.X + (1f / 256) - snappedX) * GlyphCache.SubpixelBins));
            GlyphEntry entry = cache.Get(GlyphIds.Font(glyph.Glyph, font), GlyphIds.Glyph(glyph.Glyph), size, bin);
            if (entry.Width == 0)
            {
                continue;
            }

            Vector4 box = GlyphBox(entry);

            snappedX += carried.X;
            if (glide)
            {
                (snappedX, baseline) = (snappedX + move.X, baseline + move.Y);
            }

            ref QuadPrimitive quad = ref scene.AddQuad();
            quad.Bounds = new Vector4(
                (snappedX + box.X) * inv, (baseline - box.Y) * inv, box.Z * inv, box.W * inv);
            quad.CornerRadii = new Vector4(entry.X, entry.Y, entry.Width, entry.Height);
            quad.Background = InkOf(glyph, color);
            quad.Opacity = opacity;
            quad.Clip = screenClip;
            quad.Kind = entry.Color ? QuadPrimitive.KindColorGlyph : QuadPrimitive.KindGlyph;
            if (glide || carried != Vector2.Zero)
            {
                quad.GlyphScale = 1; // resampled 1:1 at the fractional position
            }

            ResampleIfScaled(ref quad, entry);
            emitted++;
        }

        scene.CurrentTransform = frame.World;
        return emitted;
    }

    // Close to the size it rests at (a page zooming into place): the glyphs it will be drawn with once it
    // rests, snapped where they will be, resampled through the transform. As the zoom ends they become exactly
    // those pixels, rather than switching from a size bucket's glyphs to them.
    private int EmitNearRest(Scene.Scene scene, ReadOnlySpan<PlacedGlyph> run, ref Frame frame, FontId font,
        float pixelSize, Vector4 color, float opacity, RectF clipRect, float scale)
    {
        GlyphCache cache = Glyphs!;
        int emitted = 0;
        float inverseScale = 1 / scale;
        Vector4 restClip = ToVector(clipRect);
        foreach (ref readonly PlacedGlyph glyph in run)
        {
            float px = (frame.Rect.X + glyph.X) * scale;
            float baseline = PixelSnap.Round((frame.Rect.Y + glyph.Y) * scale);
            float snappedX = PixelSnap.Floor(px);
            int bin = Math.Min(
                GlyphCache.SubpixelBins - 1, (int)((px + (1f / 256) - snappedX) * GlyphCache.SubpixelBins));
            GlyphEntry entry = cache.Get(
                GlyphIds.Font(glyph.Glyph, font), GlyphIds.Glyph(glyph.Glyph), pixelSize, bin);
            if (entry.Width == 0)
            {
                continue;
            }

            Vector4 box = GlyphBox(entry);

            ref QuadPrimitive quad = ref scene.AddQuad();
            quad.Bounds = new Vector4(
                (snappedX + box.X) * inverseScale,
                (baseline - box.Y) * inverseScale,
                box.Z * inverseScale,
                box.W * inverseScale);
            quad.CornerRadii = new Vector4(entry.X, entry.Y, entry.Width, entry.Height);
            quad.Background = InkOf(glyph, color);
            quad.Opacity = opacity;
            quad.Clip = restClip;
            quad.Kind = entry.Color ? QuadPrimitive.KindColorGlyph : QuadPrimitive.KindGlyph;
            quad.GlyphScale = 1;
            ResampleIfScaled(ref quad, entry);
            emitted++;
        }

        return emitted;
    }

    // Moving or turned: rasterized at raster px, from size buckets while anything animates, and resampled through
    // the transform.
    private int EmitResampled(Scene.Scene scene, ReadOnlySpan<PlacedGlyph> run, ref Frame frame, FontId font,
        float pixelSize, float raster, Vector4 color, float opacity, RectF clipRect, float scale)
    {
        GlyphCache cache = Glyphs!;
        int emitted = 0;
        float texelSize = 1 / (raster / pixelSize * scale); // local px per texel
        Vector4 clip = ToVector(clipRect);
        foreach (ref readonly PlacedGlyph glyph in run)
        {
            float px = frame.Rect.X + glyph.X, py = frame.Rect.Y + glyph.Y;
            GlyphEntry entry = cache.Get(GlyphIds.Font(glyph.Glyph, font), GlyphIds.Glyph(glyph.Glyph), raster, 0);
            if (entry.Width == 0)
            {
                continue;
            }

            Vector4 box = GlyphBox(entry);

            ref QuadPrimitive quad = ref scene.AddQuad();
            quad.Bounds = new Vector4(
                px + (box.X * texelSize),
                py - (box.Y * texelSize),
                box.Z * texelSize,
                box.W * texelSize);
            quad.CornerRadii = new Vector4(entry.X, entry.Y, entry.Width, entry.Height);
            quad.Background = InkOf(glyph, color);
            quad.Opacity = opacity;
            quad.Clip = clip;
            quad.Kind = entry.Color ? QuadPrimitive.KindColorGlyph : QuadPrimitive.KindGlyph;
            quad.GlyphScale = texelSize * scale;
            ResampleIfScaled(ref quad, entry);
            emitted++;
        }

        return emitted;
    }

    /// <summary>
    /// True when <paramref name="world"/> has settled to a uniform scale and a move (no turn): what is under it can be
    /// drawn in the window at <paramref name="zoom"/> times its size, snapped to pixels.
    /// </summary>
    private static bool SnapsToWindow(in World world, out float zoom)
    {
        zoom = world.Matrix.M11;
        // A move alone is drawn in the window while it moves too: resampled through it at a size bucket, text came
        // out softer and a little different, and changed back the moment the move settled (a page sliding in popped
        // at the end).
        if (IsMove(in world.Matrix))
        {
            return true;
        }

        return world.Settled
            && world.Matrix.M12 == 0
            && world.Matrix.M21 == 0
            && zoom > 0
            && MathF.Abs(zoom - world.Matrix.M22) <= 1e-5f * zoom;
    }

    /// <summary>
    /// True when world <paramref name="world"/> is still moving, has no turn, and is within a size bucket of the size
    /// it rests at (taken as its own size): what is under it is drawn from the bitmaps it will rest with.
    /// </summary>
    private bool NearRest(int world)
    {
        ref World space = ref _worlds[world];
        if (space.Settled || space.Matrix.M12 != 0 || space.Matrix.M21 != 0)
        {
            return false;
        }

        float zoom = WorldScale(world);
        return zoom is > 0.84f and < 1.19f;
    }

    /// <summary>True when <paramref name="matrix"/> only moves: no scale and no turn.</summary>
    private static bool IsMove(in Matrix3x2 matrix) =>
        matrix.M11 == 1 && matrix.M22 == 1 && matrix.M12 == 0 && matrix.M21 == 0;

    /// <summary>
    /// Window px per local px along the more stretched axis of world <paramref name="world"/> (1 for none).
    /// </summary>
    private float WorldScale(int world)
    {
        if (world == 0)
        {
            return 1;
        }

        ref Matrix3x2 matrix = ref _worlds[world].Matrix;
        return MathF.Max(
            MathF.Sqrt((matrix.M11 * matrix.M11) + (matrix.M12 * matrix.M12)),
            MathF.Sqrt((matrix.M21 * matrix.M21) + (matrix.M22 * matrix.M22)));
    }

    /// <summary>
    /// Text whose size is animating: glyphs come from the next size bucket up (four per octave, so at most
    /// about 19% larger than drawn) and are resampled to their exact size and unsnapped position. A
    /// 12 → 48 px animation then rasterizes 9 sizes instead of one per frame.
    /// </summary>
    private int EmitBucketedGlyphs(Scene.Scene scene, ReadOnlySpan<PlacedGlyph> run, ref Frame frame, FontId font,
        float pixelSize, Vector4 color, float opacity, Vector4 clip, float scale)
    {
        float bucket = SizeBucket(pixelSize);
        float shrink = pixelSize / bucket;
        float inverseScale = 1 / scale;
        int emitted = 0;
        foreach (ref readonly PlacedGlyph glyph in run)
        {
            float px = (frame.Rect.X + glyph.X) * scale;
            float py = (frame.Rect.Y + glyph.Y) * scale;
            GlyphEntry entry = Glyphs!.Get(GlyphIds.Font(glyph.Glyph, font), GlyphIds.Glyph(glyph.Glyph), bucket, 0);
            if (entry.Width == 0)
            {
                continue;
            }

            Vector4 box = GlyphBox(entry);

            ref QuadPrimitive quad = ref scene.AddQuad();
            quad.Bounds = new Vector4(
                (px + (box.X * shrink)) * inverseScale,
                (py - (box.Y * shrink)) * inverseScale,
                box.Z * shrink * inverseScale,
                box.W * shrink * inverseScale);
            quad.CornerRadii = new Vector4(entry.X, entry.Y, entry.Width, entry.Height);
            quad.Background = InkOf(glyph, color);
            quad.Opacity = opacity;
            quad.Clip = clip;
            quad.Kind = entry.Color ? QuadPrimitive.KindColorGlyph : QuadPrimitive.KindGlyph;
            quad.GlyphScale = shrink;
            ResampleIfScaled(ref quad, entry);
            emitted++;
        }

        return emitted;
    }

    /// <summary>
    /// A glyph's or path's box from its pen, in the pixels it was asked for: its bitmap's, times the entry's scale
    /// where it was drawn from a smaller raster (too big for the atlas).
    /// </summary>
    private static Vector4 GlyphBox(in GlyphEntry entry) => new(
        entry.Left * entry.Scale, entry.Top * entry.Scale, entry.Width * entry.Scale, entry.Height * entry.Scale);

    /// <summary>A glyph drawn from a smaller raster is resampled to its box, not drawn a texel to a pixel.</summary>
    private static void ResampleIfScaled(ref QuadPrimitive quad, in GlyphEntry entry)
    {
        if (entry.Scale != 1 && quad.GlyphScale == 0)
        {
            quad.GlyphScale = entry.Scale;
        }
    }

    /// <summary>The smallest size of the form 2^(n/4) at or above <paramref name="pixelSize"/>.</summary>
    internal static float SizeBucket(float pixelSize)
    {
        float steps = MathF.Ceiling((MathF.Log2(pixelSize) * 4) - 1e-3f);
        return MathF.Pow(2, steps / 4);
    }
}
