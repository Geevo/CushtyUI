// The folder groups the COLR painter; the namespace is the project's, as the rasteriser does.
#pragma warning disable IDE0130

using CushtyUI.Text.Fonts.Tables;

namespace CushtyUI.Text.Fonts;

/// <summary>
/// Premultiplied BGRA32 pixel operations and all 28 COLR v1 Porter-Duff / blend composite modes, matching
/// HarfBuzz's harfbuzz-raster (hb-raster-utils.hh and hb-raster-image.cc, MIT).
/// </summary>
internal static class ColorCompositor
{
    public static byte Div255(uint value)
    {
        return (byte)((value + 255u) >> 8);
    }

    public static uint PackPixel(byte blue, byte green, byte red, byte alpha)
    {
        return blue
            | ((uint)green << 8)
            | ((uint)red << 16)
            | ((uint)alpha << 24);
    }

    /// <summary>Converts unpremultiplied BGRA to premultiplied BGRA32.</summary>
    public static uint ColorToPremulPixel(uint bgra)
    {
        uint alpha = bgra >> 24;
        byte blue = Div255((bgra & 0xFF) * alpha);
        byte green = Div255(((bgra >> 8) & 0xFF) * alpha);
        byte red = Div255(((bgra >> 16) & 0xFF) * alpha);
        return PackPixel(blue, green, red, (byte)alpha);
    }

    /// <summary>Scales a premultiplied BGRA32 pixel by an 8-bit alpha.</summary>
    public static uint AlphaMul(uint pixel, uint alpha)
    {
        if (alpha == 255)
        {
            return pixel;
        }

        if (alpha == 0)
        {
            return 0;
        }

        byte blue = Div255((pixel & 0xFF) * alpha);
        byte green = Div255(((pixel >> 8) & 0xFF) * alpha);
        byte red = Div255(((pixel >> 16) & 0xFF) * alpha);
        byte outAlpha = Div255((pixel >> 24) * alpha);
        return PackPixel(blue, green, red, outAlpha);
    }

    /// <summary>SRC_OVER: premultiplied <paramref name="src"/> over premultiplied <paramref name="dst"/>.</summary>
    public static uint SrcOver(uint src, uint dst)
    {
        uint srcAlpha = src >> 24;
        if (srcAlpha == 255)
        {
            return src;
        }

        if (srcAlpha == 0)
        {
            return dst;
        }

        uint invAlpha = 255u - srcAlpha;
        byte blue = (byte)(Div255((dst & 0xFF) * invAlpha) + (src & 0xFF));
        byte green = (byte)(Div255(((dst >> 8) & 0xFF) * invAlpha) + ((src >> 8) & 0xFF));
        byte red = (byte)(Div255(((dst >> 16) & 0xFF) * invAlpha) + ((src >> 16) & 0xFF));
        byte alpha = (byte)(Div255((dst >> 24) * invAlpha) + srcAlpha);
        return PackPixel(blue, green, red, alpha);
    }

    /// <summary>Composites <paramref name="src"/> onto <paramref name="dst"/> in place.</summary>
    public static void CompositeSurface(Span<uint> dst, ReadOnlySpan<uint> src, ColorCompositeMode mode)
    {
        int count = Math.Min(dst.Length, src.Length);
        if (mode == ColorCompositeMode.SrcOver)
        {
            // A group is mostly empty, and an empty pixel leaves the one under it as it is: skip runs of them.
            int at = 0;
            while (at < count)
            {
                int skip = src[at..count].IndexOfAnyExcept(0u);
                if (skip < 0)
                {
                    break;
                }

                at += skip;
                int run = src[at..count].IndexOf(0u);
                int end = run < 0 ? count : at + run;
                for (int i = at; i < end; i++)
                {
                    dst[i] = SrcOver(src[i], dst[i]);
                }

                at = end;
            }

            return;
        }

        if (mode == ColorCompositeMode.Clear)
        {
            dst[..count].Clear();
            return;
        }

        if (mode == ColorCompositeMode.Src)
        {
            src[..count].CopyTo(dst[..count]);
            return;
        }

        if (mode == ColorCompositeMode.Dest)
        {
            return;
        }

        for (int i = 0; i < count; i++)
        {
            dst[i] = CompositePixel(src[i], dst[i], mode);
        }
    }

    /// <summary>Composites one premultiplied BGRA32 pixel using <paramref name="mode"/>.</summary>
    public static uint CompositePixel(uint src, uint dst, ColorCompositeMode mode)
    {
        uint srcAlpha = src >> 24;
        uint dstAlpha = dst >> 24;

        switch (mode)
        {
            case ColorCompositeMode.Clear:
                return 0;

            case ColorCompositeMode.Src:
                return src;

            case ColorCompositeMode.Dest:
                return dst;

            case ColorCompositeMode.SrcOver:
                return SrcOver(src, dst);

            case ColorCompositeMode.DestOver:
                return SrcOver(dst, src);

            case ColorCompositeMode.SrcIn:
                return AlphaMul(src, dstAlpha);

            case ColorCompositeMode.DestIn:
                return AlphaMul(dst, srcAlpha);

            case ColorCompositeMode.SrcOut:
                return AlphaMul(src, 255u - dstAlpha);

            case ColorCompositeMode.DestOut:
                return AlphaMul(dst, 255u - srcAlpha);

            case ColorCompositeMode.SrcAtop:
                return AddClamped(AlphaMul(src, dstAlpha), AlphaMul(dst, 255u - srcAlpha));

            case ColorCompositeMode.DestAtop:
                return AddClamped(AlphaMul(dst, srcAlpha), AlphaMul(src, 255u - dstAlpha));

            case ColorCompositeMode.Xor:
                return AddClamped(AlphaMul(src, 255u - dstAlpha), AlphaMul(dst, 255u - srcAlpha));

            case ColorCompositeMode.Plus:
                return AddClamped(src, dst);

            case ColorCompositeMode.Multiply:
            case ColorCompositeMode.Screen:
            case ColorCompositeMode.Overlay:
            case ColorCompositeMode.Darken:
            case ColorCompositeMode.Lighten:
            case ColorCompositeMode.ColorDodge:
            case ColorCompositeMode.ColorBurn:
            case ColorCompositeMode.HardLight:
            case ColorCompositeMode.SoftLight:
            case ColorCompositeMode.Difference:
            case ColorCompositeMode.Exclusion:
                return ApplySeparableBlend(src, dst, mode);

            case ColorCompositeMode.HslHue:
            case ColorCompositeMode.HslSaturation:
            case ColorCompositeMode.HslColor:
            case ColorCompositeMode.HslLuminosity:
                return ApplyHslBlend(src, dst, mode);

            default:
                return SrcOver(src, dst);
        }
    }

    private static uint AddClamped(uint first, uint second)
    {
        byte blue = (byte)Math.Min(255u, (first & 0xFF) + (second & 0xFF));
        byte green = (byte)Math.Min(255u, ((first >> 8) & 0xFF) + ((second >> 8) & 0xFF));
        byte red = (byte)Math.Min(255u, ((first >> 16) & 0xFF) + ((second >> 16) & 0xFF));
        byte alpha = (byte)Math.Min(255u, (first >> 24) + (second >> 24));
        return PackPixel(blue, green, red, alpha);
    }

    private static void UnpackToFloat(uint pixel, out float red, out float green, out float blue, out float alpha)
    {
        blue = (pixel & 0xFF) / 255f;
        green = ((pixel >> 8) & 0xFF) / 255f;
        red = ((pixel >> 16) & 0xFF) / 255f;
        alpha = (pixel >> 24) / 255f;
    }

    private static uint PackFromFloat(float red, float green, float blue, float alpha)
    {
        byte outBlue = (byte)((Math.Clamp(blue, 0f, 1f) * 255f) + 0.5f);
        byte outGreen = (byte)((Math.Clamp(green, 0f, 1f) * 255f) + 0.5f);
        byte outRed = (byte)((Math.Clamp(red, 0f, 1f) * 255f) + 0.5f);
        byte outAlpha = (byte)((Math.Clamp(alpha, 0f, 1f) * 255f) + 0.5f);
        return PackPixel(outBlue, outGreen, outRed, outAlpha);
    }

    private static uint ApplySeparableBlend(uint src, uint dst, ColorCompositeMode mode)
    {
        UnpackToFloat(src, out float sr, out float sg, out float sb, out float sa);
        UnpackToFloat(dst, out float dr, out float dg, out float db, out float da);

        float usr = sa > 0f ? sr / sa : 0f;
        float usg = sa > 0f ? sg / sa : 0f;
        float usb = sa > 0f ? sb / sa : 0f;
        float udr = da > 0f ? dr / da : 0f;
        float udg = da > 0f ? dg / da : 0f;
        float udb = da > 0f ? db / da : 0f;

        float br = BlendChannel(usr, udr, mode);
        float bg = BlendChannel(usg, udg, mode);
        float bb = BlendChannel(usb, udb, mode);

        float ra = sa + da - (sa * da);
        float rr = (sa * da * br) + (sa * (1f - da) * usr) + ((1f - sa) * da * udr);
        float rg = (sa * da * bg) + (sa * (1f - da) * usg) + ((1f - sa) * da * udg);
        float rb = (sa * da * bb) + (sa * (1f - da) * usb) + ((1f - sa) * da * udb);
        return PackFromFloat(rr, rg, rb, ra);
    }

    private static float BlendChannel(float sc, float dc, ColorCompositeMode mode)
    {
        switch (mode)
        {
            case ColorCompositeMode.Multiply:
                return sc * dc;

            case ColorCompositeMode.Screen:
                return sc + dc - (sc * dc);

            case ColorCompositeMode.Overlay:
                return dc <= 0.5f ? 2f * sc * dc : 1f - (2f * (1f - sc) * (1f - dc));

            case ColorCompositeMode.Darken:
                return MathF.Min(sc, dc);

            case ColorCompositeMode.Lighten:
                return MathF.Max(sc, dc);

            case ColorCompositeMode.ColorDodge:
                if (dc <= 0f)
                {
                    return 0f;
                }

                if (sc >= 1f)
                {
                    return 1f;
                }

                return MathF.Min(1f, dc / (1f - sc));

            case ColorCompositeMode.ColorBurn:
                if (dc >= 1f)
                {
                    return 1f;
                }

                if (sc <= 0f)
                {
                    return 0f;
                }

                return 1f - MathF.Min(1f, (1f - dc) / sc);

            case ColorCompositeMode.HardLight:
                return sc <= 0.5f ? 2f * sc * dc : 1f - (2f * (1f - sc) * (1f - dc));

            case ColorCompositeMode.SoftLight:
                if (sc <= 0.5f)
                {
                    return dc - ((1f - (2f * sc)) * dc * (1f - dc));
                }

                float factor = dc <= 0.25f ? ((((16f * dc) - 12f) * dc) + 4f) * dc : MathF.Sqrt(dc);
                return dc + (((2f * sc) - 1f) * (factor - dc));

            case ColorCompositeMode.Difference:
                return MathF.Abs(sc - dc);

            case ColorCompositeMode.Exclusion:
                return sc + dc - (2f * sc * dc);

            default:
                return sc;
        }
    }

    private static float HslLuminosity(float red, float green, float blue)
    {
        return (0.299f * red) + (0.587f * green) + (0.114f * blue);
    }

    private static float HslSaturation(float red, float green, float blue)
    {
        return MathF.Max(MathF.Max(red, green), blue) - MathF.Min(MathF.Min(red, green), blue);
    }

    private static void HslClipColor(ref float red, ref float green, ref float blue)
    {
        float lum = HslLuminosity(red, green, blue);
        float min = MathF.Min(MathF.Min(red, green), blue);
        float max = MathF.Max(MathF.Max(red, green), blue);
        if (min < 0f)
        {
            float delta = lum - min;
            if (delta > 0f)
            {
                red = lum + ((red - lum) * lum / delta);
                green = lum + ((green - lum) * lum / delta);
                blue = lum + ((blue - lum) * lum / delta);
            }
        }

        if (max > 1f)
        {
            float delta = max - lum;
            if (delta > 0f)
            {
                red = lum + ((red - lum) * (1f - lum) / delta);
                green = lum + ((green - lum) * (1f - lum) / delta);
                blue = lum + ((blue - lum) * (1f - lum) / delta);
            }
        }
    }

    private static void HslSetLuminosity(ref float red, ref float green, ref float blue, float targetLum)
    {
        float delta = targetLum - HslLuminosity(red, green, blue);
        red += delta;
        green += delta;
        blue += delta;
        HslClipColor(ref red, ref green, ref blue);
    }

    private static void HslSetSaturationInner(ref float min, ref float mid, ref float max, float targetSat)
    {
        if (max > min)
        {
            mid = (mid - min) * targetSat / (max - min);
            max = targetSat;
        }
        else
        {
            mid = 0f;
            max = 0f;
        }

        min = 0f;
    }

    private static void HslSetSaturation(ref float red, ref float green, ref float blue, float targetSat)
    {
        if (red <= green)
        {
            if (green <= blue)
            {
                HslSetSaturationInner(ref red, ref green, ref blue, targetSat);
            }
            else if (red <= blue)
            {
                HslSetSaturationInner(ref red, ref blue, ref green, targetSat);
            }
            else
            {
                HslSetSaturationInner(ref blue, ref red, ref green, targetSat);
            }
        }
        else
        {
            if (red <= blue)
            {
                HslSetSaturationInner(ref green, ref red, ref blue, targetSat);
            }
            else if (green <= blue)
            {
                HslSetSaturationInner(ref green, ref blue, ref red, targetSat);
            }
            else
            {
                HslSetSaturationInner(ref blue, ref green, ref red, targetSat);
            }
        }
    }

    private static uint ApplyHslBlend(uint src, uint dst, ColorCompositeMode mode)
    {
        UnpackToFloat(src, out float sr, out float sg, out float sb, out float sa);
        UnpackToFloat(dst, out float dr, out float dg, out float db, out float da);

        float usr = sa > 0f ? sr / sa : 0f;
        float usg = sa > 0f ? sg / sa : 0f;
        float usb = sa > 0f ? sb / sa : 0f;
        float udr = da > 0f ? dr / da : 0f;
        float udg = da > 0f ? dg / da : 0f;
        float udb = da > 0f ? db / da : 0f;

        float br;
        float bg;
        float bb;
        if (mode == ColorCompositeMode.HslHue)
        {
            br = usr;
            bg = usg;
            bb = usb;
            HslSetSaturation(ref br, ref bg, ref bb, HslSaturation(udr, udg, udb));
            HslSetLuminosity(ref br, ref bg, ref bb, HslLuminosity(udr, udg, udb));
        }
        else if (mode == ColorCompositeMode.HslSaturation)
        {
            br = udr;
            bg = udg;
            bb = udb;
            HslSetSaturation(ref br, ref bg, ref bb, HslSaturation(usr, usg, usb));
            HslSetLuminosity(ref br, ref bg, ref bb, HslLuminosity(udr, udg, udb));
        }
        else if (mode == ColorCompositeMode.HslColor)
        {
            br = usr;
            bg = usg;
            bb = usb;
            HslSetLuminosity(ref br, ref bg, ref bb, HslLuminosity(udr, udg, udb));
        }
        else
        {
            br = udr;
            bg = udg;
            bb = udb;
            HslSetLuminosity(ref br, ref bg, ref bb, HslLuminosity(usr, usg, usb));
        }

        float ra = sa + da - (sa * da);
        float rr = (sa * da * br) + (sa * (1f - da) * usr) + ((1f - sa) * da * udr);
        float rg = (sa * da * bg) + (sa * (1f - da) * usg) + ((1f - sa) * da * udg);
        float rb = (sa * da * bb) + (sa * (1f - da) * usb) + ((1f - sa) * da * udb);
        return PackFromFloat(rr, rg, rb, ra);
    }
}
