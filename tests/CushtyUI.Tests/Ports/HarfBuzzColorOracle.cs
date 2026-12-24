using System.Runtime.InteropServices;

namespace CushtyUI.Tests.Ports;

internal static partial class Oracle
{
    /// <summary>
    /// HarfBuzz's harfbuzz-raster paint oracle, bound the same way CushtyUI master's ColorGlyphPainter.cs binds it,
    /// so our C# COLR v0/v1 painter can be compared pixel-for-pixel against what master paints.
    /// </summary>
    public static unsafe partial class HarfBuzzColor
    {
        private const int MemoryModeReadOnly = 1;

        [StructLayout(LayoutKind.Sequential)]
        private struct GlyphExtents
        {
            public int XBearing;
            public int YBearing;
            public int Width;
            public int Height;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RasterExtents
        {
            public int XOrigin;
            public int YOrigin;
            public uint Width;
            public uint Height;
            public uint Stride;
        }

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_blob_create")]
        private static partial nint BlobCreate(byte* data, uint length, int mode, nint user, nint destroy);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_blob_destroy")]
        private static partial void BlobDestroy(nint blob);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_face_create")]
        private static partial nint FaceCreate(nint blob, uint index);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_face_destroy")]
        private static partial void FaceDestroy(nint face);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_face_get_upem")]
        private static partial uint FaceGetUpem(nint face);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_font_create")]
        private static partial nint FontCreate(nint face);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_font_destroy")]
        private static partial void FontDestroy(nint font);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_font_set_var_coords_design")]
        private static partial void FontSetVarCoordsDesign(nint font, float* coords, uint length);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_ot_color_has_paint")]
        private static partial int HasPaint(nint face);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_ot_color_has_layers")]
        private static partial int HasLayers(nint face);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_ot_color_glyph_has_paint")]
        private static partial int GlyphHasPaint(nint face, uint glyph);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_ot_color_glyph_get_layers")]
        private static partial uint GlyphGetLayers(nint face, uint glyph, uint start, uint* count, nint layers);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_font_get_glyph_extents")]
        private static partial int GetGlyphExtents(nint font, uint glyph, GlyphExtents* extents);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_raster_paint_create_or_fail")]
        private static partial nint PaintCreate();

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_raster_paint_destroy")]
        private static partial void PaintDestroy(nint paint);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_raster_paint_set_transform")]
        private static partial void PaintSetTransform(
            nint paint, float xx, float yx, float xy, float yy, float dx, float dy);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_raster_paint_set_extents")]
        private static partial void PaintSetExtents(nint paint, RasterExtents* extents);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_raster_paint_set_foreground")]
        private static partial void PaintSetForeground(nint paint, uint foreground);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_raster_paint_glyph")]
        private static partial int PaintGlyph(
            nint paint, nint font, uint glyph, float penX, float penY, uint palette, uint foreground);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_raster_paint_render")]
        private static partial nint PaintRender(nint paint);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_raster_paint_recycle_image")]
        private static partial void PaintRecycleImage(nint paint, nint image);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_raster_image_get_buffer")]
        private static partial byte* ImageGetBuffer(nint image);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_raster_image_get_extents")]
        private static partial void ImageGetExtents(nint image, RasterExtents* extents);

        /// <summary>A painted colour glyph from harfbuzz-raster, top-to-bottom premultiplied BGRA32.</summary>
        public sealed record PaintedGlyph(int Left, int Top, int Width, int Height, int Stride, byte[] Pixels);

        public sealed class Face : IDisposable
        {
            private readonly byte* _memory;
            private readonly nint _blob;
            private readonly nint _face;
            private readonly nint _font;
            private nint _paint;

            public Face(byte[] fontData, int faceIndex = 0)
            {
                _memory = (byte*)NativeMemory.Alloc((nuint)Math.Max(fontData.Length, 1));
                fontData.CopyTo(new Span<byte>(_memory, fontData.Length));
                _blob = BlobCreate(_memory, (uint)fontData.Length, MemoryModeReadOnly, 0, 0);
                _face = FaceCreate(_blob, (uint)faceIndex);
                _font = FontCreate(_face);
                _paint = PaintCreate();
            }

            public bool FaceHasColor => HasPaint(_face) != 0 || HasLayers(_face) != 0;

            public bool GlyphHasColor(uint glyph)
            {
                uint layers = 0;
                return GlyphHasPaint(_face, glyph) != 0
                    || GlyphGetLayers(_face, glyph, 0, &layers, 0) != 0;
            }

            public void SetDesignCoordinates(ReadOnlySpan<float> coords)
            {
                fixed (float* ptr = coords)
                {
                    FontSetVarCoordsDesign(_font, ptr, (uint)coords.Length);
                }
            }

            /// <summary>
            /// Paints a glyph using the exact same canvas calculation, flip and trim as CushtyUI master's
            /// ColorGlyphPainter.TryPaint.
            /// </summary>
            public bool TryPaint(
                uint glyph,
                float pixelSize,
                float subpixelX,
                out PaintedGlyph? result,
                uint paletteIndex = 0,
                uint foregroundHbColor = 0x000000FF)
            {
                result = null;
                if (_paint == 0 || !GlyphHasColor(glyph))
                {
                    return false;
                }

                int unitsPerEm = (int)FaceGetUpem(_face);
                if (unitsPerEm <= 0)
                {
                    return false;
                }

                double scale = pixelSize / unitsPerEm;
                GlyphExtents extents = default;
                GetGlyphExtents(_font, glyph, &extents);
                double x0 = Math.Min(extents.XBearing, -0.25 * unitsPerEm);
                double x1 = Math.Max(extents.XBearing + extents.Width, 1.25 * unitsPerEm);
                double y1 = Math.Max(extents.YBearing, 1.1 * unitsPerEm);
                double y0 = Math.Min(extents.YBearing + extents.Height, -0.35 * unitsPerEm);
                int left = (int)Math.Floor((x0 * scale) + subpixelX) - 1;
                int right = (int)Math.Ceiling((x1 * scale) + subpixelX) + 1;
                int top = (int)Math.Ceiling(y1 * scale) + 1;
                int bottom = (int)Math.Floor(y0 * scale) - 1;
                int width = right - left;
                int height = top - bottom;
                if (width <= 0 || height <= 0 || width > 4096 || height > 4096)
                {
                    return false;
                }

                return PaintCanvasInternal(
                    glyph, left, bottom, width, height, (float)scale, 0f, 0f, (float)scale, subpixelX, 0f,
                    paletteIndex, foregroundHbColor, trim: true, out result);
            }

            public bool TryPaintCanvas(
                uint glyph,
                int xOrigin,
                int yOrigin,
                int width,
                int height,
                float xx,
                float yx,
                float xy,
                float yy,
                float dx,
                float dy,
                out PaintedGlyph? result,
                uint paletteIndex = 0,
                uint foregroundHbColor = 0x000000FF)
            {
                return PaintCanvasInternal(
                    glyph, xOrigin, yOrigin, width, height, xx, yx, xy, yy, dx, dy,
                    paletteIndex, foregroundHbColor, trim: false, out result);
            }

            private bool PaintCanvasInternal(
                uint glyph,
                int xOrigin,
                int yOrigin,
                int width,
                int height,
                float xx,
                float yx,
                float xy,
                float yy,
                float dx,
                float dy,
                uint paletteIndex,
                uint foregroundHbColor,
                bool trim,
                out PaintedGlyph? result)
            {
                result = null;
                PaintSetTransform(_paint, xx, yx, xy, yy, dx, dy);
                var want = new RasterExtents
                {
                    XOrigin = xOrigin,
                    YOrigin = yOrigin,
                    Width = (uint)width,
                    Height = (uint)height,
                };
                PaintSetExtents(_paint, &want);
                PaintSetForeground(_paint, foregroundHbColor);
                PaintGlyph(_paint, _font, glyph, 0f, 0f, paletteIndex, foregroundHbColor);
                nint raster = PaintRender(_paint);
                if (raster == 0)
                {
                    return false;
                }

                RasterExtents rendered;
                ImageGetExtents(raster, &rendered);
                byte* buffer = ImageGetBuffer(raster);
                if (buffer == null || rendered.Width != (uint)width || rendered.Height != (uint)height)
                {
                    PaintRecycleImage(_paint, raster);
                    return false;
                }

                int stride = width * 4;
                var pixels = new byte[stride * height];
                for (int y = 0; y < height; y++)
                {
                    new ReadOnlySpan<byte>(buffer + ((height - 1 - y) * rendered.Stride), stride)
                        .CopyTo(pixels.AsSpan(y * stride, stride));
                }

                PaintRecycleImage(_paint, raster);

                int top = yOrigin + height;
                if (!trim)
                {
                    result = new PaintedGlyph(xOrigin, top, width, height, stride, pixels);
                    return true;
                }

                int minX = width;
                int minY = height;
                int maxX = -1;
                int maxY = -1;
                for (int y = 0; y < height; y++)
                {
                    int row = y * stride;
                    for (int x = 0; x < width; x++)
                    {
                        if (pixels[row + (x * 4) + 3] == 0)
                        {
                            continue;
                        }

                        if (x < minX)
                        {
                            minX = x;
                        }

                        if (x > maxX)
                        {
                            maxX = x;
                        }

                        if (y < minY)
                        {
                            minY = y;
                        }

                        maxY = y;
                    }
                }

                if (maxX < 0)
                {
                    result = new PaintedGlyph(0, 0, 0, 0, 0, []);
                    return true;
                }

                int trimmedWidth = maxX - minX + 1;
                int trimmedHeight = maxY - minY + 1;
                var trimmed = new byte[trimmedWidth * 4 * trimmedHeight];
                for (int y = 0; y < trimmedHeight; y++)
                {
                    pixels.AsSpan(((minY + y) * stride) + (minX * 4), trimmedWidth * 4)
                        .CopyTo(trimmed.AsSpan(y * trimmedWidth * 4, trimmedWidth * 4));
                }

                result = new PaintedGlyph(
                    xOrigin + minX, top - minY, trimmedWidth, trimmedHeight, trimmedWidth * 4, trimmed);
                return true;
            }

            public void Dispose()
            {
                if (_paint != 0)
                {
                    PaintDestroy(_paint);
                    _paint = 0;
                }

                FontDestroy(_font);
                FaceDestroy(_face);
                BlobDestroy(_blob);
                NativeMemory.Free(_memory);
            }
        }
    }
}
