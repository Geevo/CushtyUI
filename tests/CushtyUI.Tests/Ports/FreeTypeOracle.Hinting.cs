// Binds the parts of FreeType 2.14.3 (include/freetype/freetype.h, ftimage.h and ftadvanc.h) the auto-hinter's
// comparison needs (FreeType License; David Turner, Robert Wilhelm and Werner Lemberg).

using System.Runtime.InteropServices;
using CushtyUI.Text.Fonts;

namespace CushtyUI.Tests.Ports;

internal static partial class Oracle
{
    /// <summary>
    /// FreeType 2.14.3 as CushtyUI builds it (no HarfBuzz in its auto-hinter, no stem darkening), one face at a time:
    /// the oracle the C# auto-hinter is compared with, and the font behind it, so both read the same outlines.
    /// Not thread-safe: a face is one test's.
    /// </summary>
    public sealed unsafe partial class FreeTypeFace : IHintingFont, IDisposable
    {
        public const int LoadNoScale = 1 << 0;
        public const int LoadNoHinting = 1 << 1;
        public const int LoadForceAutohint = 1 << 5;
        public const int LoadIgnoreTransform = 1 << 11;
        public const int LoadLinearDesign = 1 << 13;
        public const int LoadTargetLight = 1 << 16;

        // FT_IMAGE_TAG('o', 'u', 't', 'l'): a slot that holds an outline, not a bitmap or an SVG document.
        private const int GlyphFormatOutline = 0x6F75746C;
        private const uint EncodingUnicode = 0x756E6963;

        private readonly nint _library;
        private readonly FaceRecord* _face;
        private readonly byte* _data;
        private bool _disposed;

        private FreeTypeFace(nint library, FaceRecord* face, byte* data, bool unicode)
        {
            _library = library;
            _face = face;
            _data = data;
            HasUnicodeMap = unicode;
            Format = Marshal.PtrToStringUTF8(GetFontFormat(face)) ?? "";
        }

        public int UnitsPerEm => _face->UnitsPerEm;

        public int GlyphCount => (int)_face->NumGlyphs.Value;

        public bool HasUnicodeMap { get; }

        /// <summary>FT_Get_Font_Format's answer: TrueType, CFF and so on.</summary>
        public string Format { get; }

        /// <summary>Whether FreeType draws the face from outlines.</summary>
        public bool Scalable => (_face->FaceFlags.Value & 1) != 0;

        /// <summary>
        /// The flags that reach the auto-hinter in light mode: FT_LOAD_TARGET_LIGHT alone for a TrueType font, its
        /// driver not hinting lightly itself, and FT_LOAD_FORCE_AUTOHINT with it for any other (CFF's driver does,
        /// ftobjs.c's FT_DRIVER_HINTS_LIGHTLY), else FreeType would hint it with the CFF hinter.
        /// </summary>
        public int LightFlags => Format == "TrueType" ? LoadTargetLight : LoadTargetLight | LoadForceAutohint;

        /// <summary>The face in <paramref name="data"/>, or null where FreeType can't open it.</summary>
        public static FreeTypeFace? Open(ReadOnlySpan<byte> data, int index = 0)
        {
            nint library;
            if (InitFreeType(&library) != 0)
            {
                return null;
            }

            byte* copy = (byte*)NativeMemory.Alloc((nuint)Math.Max(1, data.Length));
            data.CopyTo(new Span<byte>(copy, data.Length));
            FaceRecord* face;
            if (NewMemoryFace(library, copy, new CLong(data.Length), new CLong(index), &face) != 0)
            {
                DoneFreeType(library);
                NativeMemory.Free(copy);
                return null;
            }

            bool unicode = SelectCharmap(face, EncodingUnicode) == 0;
            return new FreeTypeFace(library, face, copy, unicode);
        }

        /// <summary>
        /// Sets the size to <paramref name="pixels"/> per em at 72 dpi, as CushtyUI does, and gives the size's 16.16
        /// scales from font units to 26.6 pixels; false where FreeType refuses the size.
        /// </summary>
        public bool SetPixelSize(int pixels, out long xScale, out long yScale)
        {
            xScale = 0;
            yScale = 0;
            if (SetCharSize(_face, new CLong(0), new CLong(pixels * 64), 72, 72) != 0)
            {
                return false;
            }

            xScale = _face->Size->XScale.Value;
            yScale = _face->Size->YScale.Value;
            return true;
        }

        /// <summary>FT_Set_Transform with a 16.16 matrix and a 26.6 delta.</summary>
        public void SetTransform(long xx, long xy, long yx, long yy, long deltaX, long deltaY)
        {
            var matrix = new Matrix { XX = new CLong((nint)xx), XY = new CLong((nint)xy) };
            matrix.YX = new CLong((nint)yx);
            matrix.YY = new CLong((nint)yy);
            var delta = new Vector { X = new CLong((nint)deltaX), Y = new CLong((nint)deltaY) };
            FTSetTransform(_face, &matrix, &delta);
        }

        /// <summary>
        /// FT_Load_Glyph with <paramref name="flags"/>, the slot copied into <paramref name="into"/>: FreeType's
        /// error, 0 for none. <paramref name="outline"/> is false for a slot that holds no outline.
        /// </summary>
        public int Load(uint glyph, int flags, GlyphOutline into, out bool outline)
        {
            outline = false;
            int error = LoadGlyph(_face, glyph, flags);
            if (error != 0)
            {
                return error;
            }

            GlyphSlot* slot = _face->Glyph;
            if (slot->Format != GlyphFormatOutline)
            {
                return 0;
            }

            outline = true;
            Outline* source = &slot->Outline;
            int points = source->PointCount;
            int contours = source->ContourCount;
            into.Resize(points, contours);
            for (int point = 0; point < points; point++)
            {
                into.X[point] = source->Points[point].X.Value;
                into.Y[point] = source->Points[point].Y.Value;
                into.Tags[point] = source->Tags[point];
            }

            for (int contour = 0; contour < contours; contour++)
            {
                into.ContourEnds[contour] = source->Contours[contour];
            }

            into.Metrics = new GlyphMetrics
            {
                Width = slot->Width.Value,
                Height = slot->Height.Value,
                HoriBearingX = slot->HoriBearingX.Value,
                HoriBearingY = slot->HoriBearingY.Value,
                HoriAdvance = slot->HoriAdvance.Value,
                VertBearingX = slot->VertBearingX.Value,
                VertBearingY = slot->VertBearingY.Value,
                VertAdvance = slot->VertAdvance.Value,
            };
            into.LinearHoriAdvance = slot->LinearHoriAdvance.Value;
            into.LinearVertAdvance = slot->LinearVertAdvance.Value;
            into.AdvanceX = slot->AdvanceX.Value;
            into.AdvanceY = slot->AdvanceY.Value;
            into.LsbDelta = slot->LsbDelta.Value;
            into.RsbDelta = slot->RsbDelta.Value;
            return 0;
        }

        public uint GlyphOf(uint character) => GetCharIndex(_face, new CULong(character));

        public uint NextCharacter(uint character, out uint glyph)
        {
            uint found;
            CULong next = GetNextChar(_face, new CULong(character), &found);
            glyph = found;
            return (uint)next.Value;
        }

        /// <summary>What af_loader_load_glyph loads before it hints: the outline in font units.</summary>
        public bool LoadUnscaled(uint glyph, GlyphOutline into)
        {
            int flags = LoadNoScale | LoadIgnoreTransform | LoadLinearDesign;
            return Load(glyph, flags, into, out bool outline) == 0 && outline;
        }

        /// <summary>
        /// FT_Set_Var_Design_Coordinates: sets a variable face to the 16.16 design coordinates, one per axis;
        /// FreeType's error, 0 for none. FreeType drops its auto-hinter's data for the face then, as a port's
        /// <see cref="AutoHinter"/> must be made anew.
        /// </summary>
        public int SetDesignCoordinates(ReadOnlySpan<long> coordinates)
        {
            CLong* values = stackalloc CLong[Math.Max(coordinates.Length, 1)];
            for (int i = 0; i < coordinates.Length; i++)
            {
                values[i] = new CLong(checked((int)coordinates[i]));
            }

            return SetVarDesignCoordinates(_face, (uint)coordinates.Length, values);
        }

        public bool TryGetAdvance(uint glyph, out long advance)
        {
            CLong value;
            int error = GetAdvance(_face, glyph, LoadNoScale, &value);
            advance = value.Value;
            return error == 0;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            DoneFace(_face);
            DoneFreeType(_library);
            NativeMemory.Free(_data);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FaceRecord
        {
            public CLong NumFaces;
            public CLong FaceIndex;
            public CLong FaceFlags;
            public CLong StyleFlags;
            public CLong NumGlyphs;
            public nint FamilyName;
            public nint StyleName;
            public int NumFixedSizes;
            public nint AvailableSizes;
            public int NumCharmaps;
            public nint Charmaps;
            public nint GenericData;
            public nint GenericFinalizer;
            public CLong BoxXMin;
            public CLong BoxYMin;
            public CLong BoxXMax;
            public CLong BoxYMax;
            public ushort UnitsPerEm;
            public short Ascender;
            public short Descender;
            public short Height;
            public short MaxAdvanceWidth;
            public short MaxAdvanceHeight;
            public short UnderlinePosition;
            public short UnderlineThickness;
            public GlyphSlot* Glyph;
            public SizeRecord* Size;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SizeRecord
        {
            public nint Face;
            public nint GenericData;
            public nint GenericFinalizer;
            public ushort XPixelsPerEm;
            public ushort YPixelsPerEm;
            public CLong XScale;
            public CLong YScale;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Vector
        {
            public CLong X;
            public CLong Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Matrix
        {
            public CLong XX;
            public CLong XY;
            public CLong YX;
            public CLong YY;
        }

        // Nested as in C, so each starts where C aligns it.
        [StructLayout(LayoutKind.Sequential)]
        private struct Bitmap
        {
            public uint Rows;
            public uint Width;
            public int Pitch;
            public nint Buffer;
            public ushort Grays;
            public byte PixelMode;
            public byte PaletteMode;
            public nint Palette;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Outline
        {
            public ushort ContourCount;
            public ushort PointCount;
            public Vector* Points;
            public byte* Tags;
            public ushort* Contours;
            public int Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct GlyphSlot
        {
            public nint Library;
            public nint Face;
            public nint Next;
            public uint GlyphIndex;
            public nint GenericData;
            public nint GenericFinalizer;
            public CLong Width;
            public CLong Height;
            public CLong HoriBearingX;
            public CLong HoriBearingY;
            public CLong HoriAdvance;
            public CLong VertBearingX;
            public CLong VertBearingY;
            public CLong VertAdvance;
            public CLong LinearHoriAdvance;
            public CLong LinearVertAdvance;
            public CLong AdvanceX;
            public CLong AdvanceY;
            public int Format;
            public Bitmap Bitmap;
            public int BitmapLeft;
            public int BitmapTop;
            public Outline Outline;
            public uint SubglyphCount;
            public nint Subglyphs;
            public nint ControlData;
            public CLong ControlLength;
            public CLong LsbDelta;
            public CLong RsbDelta;
        }

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Init_FreeType")]
        private static partial int InitFreeType(nint* library);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Done_FreeType")]
        private static partial int DoneFreeType(nint library);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_New_Memory_Face")]
        private static partial int NewMemoryFace(nint library, byte* data, CLong size, CLong index, FaceRecord** face);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Done_Face")]
        private static partial int DoneFace(FaceRecord* face);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Select_Charmap")]
        private static partial int SelectCharmap(FaceRecord* face, uint encoding);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Get_Font_Format")]
        private static partial nint GetFontFormat(FaceRecord* face);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Set_Char_Size")]
        private static partial int SetCharSize(FaceRecord* face, CLong width, CLong height, uint xDpi, uint yDpi);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Set_Transform")]
        private static partial void FTSetTransform(FaceRecord* face, Matrix* matrix, Vector* delta);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Load_Glyph")]
        private static partial int LoadGlyph(FaceRecord* face, uint glyph, int flags);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Get_Char_Index")]
        private static partial uint GetCharIndex(FaceRecord* face, CULong character);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Get_Next_Char")]
        private static partial CULong GetNextChar(FaceRecord* face, CULong character, uint* glyph);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Set_Var_Design_Coordinates")]
        private static partial int SetVarDesignCoordinates(FaceRecord* face, uint count, CLong* coordinates);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Get_Advance")]
        private static partial int GetAdvance(FaceRecord* face, uint glyph, int flags, CLong* advance);
    }
}
