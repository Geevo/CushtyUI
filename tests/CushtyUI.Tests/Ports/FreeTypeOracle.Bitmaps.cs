using System.Runtime.InteropServices;
using CushtyUI.Text.Fonts;

namespace CushtyUI.Tests.Ports;

internal static partial class Oracle
{
    public static unsafe partial class FreeTypeTables
    {
        // FT_LOAD_RENDER | FT_LOAD_COLOR.
        public const int LoadColorRender = (1 << 2) | (1 << 20);

        // FT_LOAD_SBITS_ONLY | FT_LOAD_COLOR | FT_LOAD_RENDER.
        public const int LoadSbitsColorRender = (1 << 14) | (1 << 2) | (1 << 20);

        // FT_GLYPH_FORMAT_BITMAP ('bits').
        public const uint FormatBitmap = 0x62697473;

        [StructLayout(LayoutKind.Sequential)]
        private struct BitmapSizeRecord
        {
            public short Height;
            public short Width;
            public CLong Size;
            public CLong XPpem;
            public CLong YPpem;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SizeRecord
        {
            public nint Face;
            public nint GenericData;
            public nint GenericFinalizer;
            public ushort XPpem;
            public ushort YPpem;
            public CLong XScale;
            public CLong YScale;
            public CLong Ascender;
            public CLong Descender;
            public CLong Height;
            public CLong MaxAdvance;
        }

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Select_Size")]
        private static partial int SelectSizeNative(nint face, int strikeIndex);

        /// <summary>A bitmap glyph as FreeType's FT_Load_Glyph left it in the slot.</summary>
        public sealed record LoadedBitmap(
            uint Format,
            int Width,
            int Rows,
            int Pitch,
            byte PixelMode,
            ushort NumGrays,
            int BitmapLeft,
            int BitmapTop,
            long MetricsWidth,
            long MetricsHeight,
            long HorizontalBearingX,
            long HorizontalBearingY,
            long HorizontalAdvance,
            long VerticalBearingX,
            long VerticalBearingY,
            long VerticalAdvance,
            long LinearHorizontalAdvance,
            long LinearVerticalAdvance,
            long AdvanceX,
            long AdvanceY,
            byte[] Pixels);

        public sealed partial class Face
        {
            /// <summary>The face's available_sizes array as FreeType built it.</summary>
            public FontBitmapSize[] FixedSizes()
            {
                int count = Record->FixedSizeCount;
                if (count <= 0 || Record->FixedSizes == 0)
                {
                    return [];
                }

                var sizes = new FontBitmapSize[count];
                var records = (BitmapSizeRecord*)Record->FixedSizes;
                for (int i = 0; i < count; i++)
                {
                    BitmapSizeRecord entry = records[i];
                    sizes[i] = new FontBitmapSize(
                        entry.Height,
                        entry.Width,
                        entry.Size.Value,
                        entry.XPpem.Value,
                        entry.YPpem.Value);
                }

                return sizes;
            }

            /// <summary>FT_Select_Size: FreeType's error and the resulting FT_Size_Metrics.</summary>
            public int SelectSize(int strikeIndex, out FontStrikeMetrics metrics)
            {
                metrics = default;
                int error = SelectSizeNative(_face, strikeIndex);
                if (error != 0)
                {
                    return error;
                }

                var size = (SizeRecord*)Record->Size;
                metrics = new FontStrikeMetrics(
                    size->XPpem,
                    size->YPpem,
                    size->XScale.Value,
                    size->YScale.Value,
                    size->Ascender.Value,
                    size->Descender.Value,
                    size->Height.Value,
                    size->MaxAdvance.Value);
                return 0;
            }

            /// <summary>FT_Load_Glyph with the given flags, returning the slot's bitmap and metrics.</summary>
            public int LoadBitmap(uint glyph, int flags, out LoadedBitmap? loaded)
            {
                loaded = null;
                int error = LoadGlyph(_face, glyph, flags);
                if (error != 0)
                {
                    return error;
                }

                GlyphSlotRecord* slot = Record->Glyph;
                int width = (int)slot->Bitmap.Width;
                int rows = (int)slot->Bitmap.Rows;
                int pitch = slot->Bitmap.Pitch;
                int absPitch = Math.Abs(pitch);
                byte[] pixels = rows > 0 && absPitch > 0 && slot->Bitmap.Buffer != null
                    ? new byte[rows * absPitch]
                    : [];
                for (int row = 0; row < rows && pixels.Length > 0; row++)
                {
                    int srcRow = pitch >= 0 ? row * pitch : (rows - 1 - row) * absPitch;
                    new ReadOnlySpan<byte>(slot->Bitmap.Buffer + srcRow, absPitch)
                        .CopyTo(pixels.AsSpan(row * absPitch, absPitch));
                }

                loaded = new LoadedBitmap(
                    slot->Format,
                    width,
                    rows,
                    absPitch,
                    slot->Bitmap.PixelMode,
                    slot->Bitmap.Grays,
                    slot->BitmapLeft,
                    slot->BitmapTop,
                    slot->Width.Value,
                    slot->Height.Value,
                    slot->HorizontalBearingX.Value,
                    slot->HorizontalBearingY.Value,
                    slot->HorizontalAdvance.Value,
                    slot->VerticalBearingX.Value,
                    slot->VerticalBearingY.Value,
                    slot->VerticalAdvance.Value,
                    slot->LinearHorizontalAdvance.Value,
                    slot->LinearVerticalAdvance.Value,
                    slot->Advance.X.Value,
                    slot->Advance.Y.Value,
                    pixels);
                return 0;
            }
        }
    }
}
