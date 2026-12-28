using System.Numerics;
using System.Runtime.InteropServices;

namespace CushtyUI.Scene;

/// <summary>
/// A rounded, optionally bordered rectangle. This exact layout is uploaded to the GPU as an
/// instance, so it is kept blittable and 16-byte aligned (128 bytes).
/// Coordinates are logical pixels; the renderer applies the DPI scale.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 16)]
internal struct QuadPrimitive
{
    public Vector4 Bounds;       // x, y, width, height
    public Vector4 CornerRadii;  // top-left, top-right, bottom-right, bottom-left; glyphs: atlas x, y, w, h (texels)
    public Vector4 Background;   // straight RGBA; glyphs: text colour
    public Vector4 BorderColor;  // straight RGBA
    public Vector4 Clip;         // x, y, width, height
    public float BorderWidth;
    public float Opacity;
    /// <summary>
    /// <see cref="KindRect"/>, <see cref="KindGlyph"/> (an 8-bit atlas coverage mask) or <see cref="KindColorGlyph"/>
    /// (a premultiplied colour atlas image).
    /// </summary>
    public float Kind;
    /// <summary>
    /// Glyphs only. 0: the atlas image is drawn 1:1 at a whole-pixel origin. Otherwise the image was
    /// rasterized at a nearby size and is resampled to the quad's bounds (text whose size is animating).
    /// </summary>
    public float GlyphScale;
    /// <summary>
    /// Index into <see cref="Scene.Transforms"/> (0 = none). With a transform, <see cref="Bounds"/> and
    /// <see cref="Clip"/> are in the transform's own (untransformed) space, and the transform's screen clip
    /// applies as well.
    /// </summary>
    public float Transform;
    /// <summary>
    /// Glass quads: index into <see cref="Scene.Glasses"/>. Liquid quads: the same, or -1 when not glass.
    /// </summary>
    public float Glass;
    /// <summary>
    /// Liquid quads: the group's first shape in <see cref="Scene.LiquidShapes"/>, and how many (up to 8).
    /// </summary>
    public float LiquidStart, LiquidCount;
    /// <summary>
    /// Rounds <see cref="Clip"/>'s corners (top-left, top-right, bottom-right, bottom-left; logical px): what is
    /// drawn is cut to the rounded rect, as a rounded box with overflow hidden cuts its children. Zero: square.
    /// </summary>
    public Vector4 ClipRadii;

    /// <summary>
    /// Images only: the source whose compressed blocks are drawn, by id, or 0 for one in the atlas. Kept bit for bit
    /// in <see cref="BorderWidth"/>, which an image has no other use for and the shader doesn't read for one.
    /// </summary>
    public int BlockImage
    {
        readonly get => BitConverter.SingleToInt32Bits(BorderWidth);
        set => BorderWidth = BitConverter.Int32BitsToSingle(value);
    }

    public const int SizeInBytes = 128;
    /// <summary>
    /// A rounded rect with a uniform solid border of <see cref="BorderWidth"/>. With <see cref="GlyphScale"/> 1
    /// (solid), 2 (dashed) or 3 (dotted), the border has a width per side instead: <see cref="BorderWidth"/> the top,
    /// <see cref="Glass"/> the right, <see cref="LiquidStart"/> the bottom and <see cref="LiquidCount"/> the left.
    /// </summary>
    public const float KindRect = 0;
    public const float KindGlyph = 1;
    public const float KindColorGlyph = 2;
    /// <summary>
    /// A premultiplied RGBA image from the image atlas: <see cref="BorderColor"/> is the source rect in atlas
    /// texels (x, y, w, h; fractional when cropped), stretched over <see cref="Bounds"/> with bilinear filtering,
    /// rounded by <see cref="CornerRadii"/>, faded by <see cref="Background"/>.W and <see cref="Opacity"/>. With
    /// <see cref="GlyphScale"/> above 0, its pixels are shown, not smoothed: how much its transform enlarges it.
    /// </summary>
    public const float KindImage = 3;
    /// <summary>
    /// A blurred rounded-rect shadow: <see cref="Bounds"/> and <see cref="CornerRadii"/> are the casting shape
    /// (offset and spread applied), <see cref="Background"/> its colour, <see cref="BorderWidth"/> the Gaussian
    /// sigma (logical px), and <see cref="BorderColor"/> = (offset x, offset y, spread, 0) so the element's own box
    /// can be cut out of it.
    /// </summary>
    public const float KindShadow = 4;
    /// <summary>
    /// A gradient-filled rounded rect: <see cref="Background"/> to <see cref="BorderColor"/> (straight RGBA),
    /// <see cref="BorderWidth"/> the angle in radians (0 = to top, clockwise, as in CSS), <see cref="GlyphScale"/>
    /// 0 for linear, 1 for radial (from the centre to the farthest corner), 2 for radial to the edges, or 2 plus a band
    /// width (logical px) for stripes, the two colours in turn along the angle from the rect's start. No border: one is
    /// drawn over it.
    /// </summary>
    public const float KindGradient = 5;
    /// <summary>
    /// Glass: a rounded rect that shows the scene drawn before it, blurred, bent near its edge and tinted by
    /// <see cref="Background"/>, with a rim light; <see cref="Glass"/> indexes its look in <see cref="Scene.Glasses"/>.
    /// A border is drawn over it as on a rect.
    /// </summary>
    public const float KindGlass = 6;
    /// <summary>
    /// A liquid group: up to 8 rounded rects (<see cref="LiquidStart"/>, <see cref="LiquidCount"/>) drawn as one
    /// shape, their distance functions joined with a smooth minimum over <see cref="CornerRadii"/>.X (logical px),
    /// so shapes closer than that grow a neck and merge. Filled with the shapes' fills blended by nearness, or
    /// drawn as glass when <see cref="Glass"/> is 0 or more. <see cref="Bounds"/> covers them all.
    /// </summary>
    public const float KindLiquid = 7;
    /// <summary>
    /// One segment of a plotted line, with the area under it: <see cref="CornerRadii"/> = its ends (ax, ay, bx, by;
    /// logical px, ax &lt;= bx), <see cref="BorderWidth"/> the line's width and <see cref="Background"/> its colour,
    /// drawn with round ends. Under it, from ax up to bx, <see cref="BorderColor"/> fills down to the baseline y in
    /// <see cref="Glass"/>, fading to nothing there from its full alpha at the y in <see cref="GlyphScale"/>
    /// (the plot's top).
    /// </summary>
    public const float KindPlot = 8;

    /// <summary>
    /// A layer: what the quads of <see cref="Scene.Layers"/>' range drew into a texture of their own, drawn at
    /// <see cref="Opacity"/> over <see cref="Bounds"/> (window coordinates, no transform), as CSS composites an element
    /// with opacity: once, as a group, so its parts don't show through each other.
    /// </summary>
    public const float KindLayer = 9;

    /// <summary>
    /// An arc with round ends: <see cref="BorderWidth"/> wide along the inside of the edge of the largest square
    /// centred in <see cref="Bounds"/>, clockwise from <see cref="CornerRadii"/>.X radians past 12 o'clock through
    /// <see cref="CornerRadii"/>.Y radians (2 pi or more: a whole ring). Its colour goes from
    /// <see cref="Background"/> at the start to <see cref="BorderColor"/> at the end.
    /// </summary>
    public const float KindArc = 10;

    /// <summary>Drawn as glass: a glass quad, or a liquid group of glass.</summary>
    public readonly bool IsGlass => Kind == KindGlass || (Kind == KindLiquid && Glass >= 0);
}
