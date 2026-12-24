using System.Runtime.InteropServices;
using System.Text;

namespace CushtyUI.Tests.Ports;

internal static partial class Oracle
{
    /// <summary>
    /// FreeType as the font tables port is compared with it: a face opened from memory, its metrics, names, flags
    /// and character maps, and glyph outlines loaded in font units, unhinted.
    /// </summary>
    public static unsafe partial class FreeTypeTables
    {
        // FT_LOAD_NO_SCALE | FT_LOAD_NO_HINTING | FT_LOAD_NO_BITMAP | FT_LOAD_LINEAR_DESIGN.
        private const int LoadInFontUnits = 1 | 2 | 8 | (1 << 13);
        private const int SfntPostTable = 5;

        [StructLayout(LayoutKind.Sequential)]
        private struct FaceRecord
        {
            public CLong FaceCount;
            public CLong FaceIndex;
            public CLong FaceFlags;
            public CLong StyleFlags;
            public CLong GlyphCount;
            public byte* FamilyName;
            public byte* StyleName;
            public int FixedSizeCount;
            public nint FixedSizes;
            public int CharacterMapCount;
            public CharacterMapRecord** CharacterMaps;
            public nint GenericData;
            public nint GenericFinalizer;
            public CLong XMin;
            public CLong YMin;
            public CLong XMax;
            public CLong YMax;
            public ushort UnitsPerEm;
            public short Ascender;
            public short Descender;
            public short Height;
            public short MaxAdvanceWidth;
            public short MaxAdvanceHeight;
            public short UnderlinePosition;
            public short UnderlineThickness;
            public GlyphSlotRecord* Glyph;
            public nint Size;
            public CharacterMapRecord* CharacterMap;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CharacterMapRecord
        {
            public nint Face;
            public uint Encoding;
            public ushort Platform;
            public ushort EncodingId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Vector
        {
            public CLong X;
            public CLong Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Bitmap
        {
            public uint Rows;
            public uint Width;
            public int Pitch;
            public byte* Buffer;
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
        private struct GlyphSlotRecord
        {
            public nint Library;
            public nint Face;
            public nint Next;
            public uint GlyphIndex;
            public nint GenericData;
            public nint GenericFinalizer;
            public CLong Width;
            public CLong Height;
            public CLong HorizontalBearingX;
            public CLong HorizontalBearingY;
            public CLong HorizontalAdvance;
            public CLong VerticalBearingX;
            public CLong VerticalBearingY;
            public CLong VerticalAdvance;
            public CLong LinearHorizontalAdvance;
            public CLong LinearVerticalAdvance;
            public Vector Advance;
            public uint Format;
            public Bitmap Bitmap;
            public int BitmapLeft;
            public int BitmapTop;
            public Outline Outline;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PostScriptRecord
        {
            public CLong FormatType;
            public CLong ItalicAngle;
            public short UnderlinePosition;
            public short UnderlineThickness;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SfntName
        {
            public ushort Platform;
            public ushort Encoding;
            public ushort Language;
            public ushort NameId;
            public byte* Text;
            public uint Length;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MultipleMasterRecord
        {
            public uint AxisCount;
            public uint DesignCount;
            public uint NamedStyleCount;
            public AxisRecord* Axes;
            public NamedStyleRecord* NamedStyles;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct AxisRecord
        {
            public byte* Name;
            public CLong Minimum;
            public CLong Default;
            public CLong Maximum;
            public CULong Tag;
            public uint NameId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NamedStyleRecord
        {
            public CLong* Coordinates;
            public uint StyleNameId;
            public uint PostScriptNameId;
        }

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Init_FreeType")]
        private static partial int InitFreeType(out nint library);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Done_FreeType")]
        private static partial int DoneFreeType(nint library);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_New_Memory_Face")]
        private static partial int NewMemoryFace(nint library, byte* file, CLong length, CLong index, out nint face);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Done_Face")]
        private static partial int DoneFace(nint face);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Load_Glyph")]
        private static partial int LoadGlyph(nint face, uint glyph, int flags);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Get_Char_Index")]
        private static partial uint CharIndex(nint face, CULong code);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Get_First_Char")]
        private static partial CULong FirstChar(nint face, uint* glyph);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Get_Next_Char")]
        private static partial CULong NextChar(nint face, CULong code, uint* glyph);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Face_GetCharVariantIndex")]
        private static partial uint CharVariantIndex(nint face, CULong code, CULong selector);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Face_GetVariantSelectors")]
        private static partial uint* VariantSelectors(nint face);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Face_GetCharsOfVariant")]
        private static partial uint* CharsOfVariant(nint face, CULong selector);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Get_Font_Format")]
        private static partial byte* FontFormat(nint face);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Get_CMap_Format")]
        private static partial CLong CMapFormat(CharacterMapRecord* map);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Get_Charmap_Index")]
        private static partial int CharmapIndex(CharacterMapRecord* map);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Get_Postscript_Name")]
        private static partial byte* PostScriptName(nint face);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Get_Sfnt_Table")]
        private static partial void* SfntTable(nint face, int tag);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Get_MM_Var")]
        private static partial int GetMultipleMasters(nint face, out MultipleMasterRecord* master);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Done_MM_Var")]
        private static partial int DoneMultipleMasters(nint library, MultipleMasterRecord* master);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Get_Var_Axis_Flags")]
        private static partial int AxisFlags(MultipleMasterRecord* master, uint axis, out uint flags);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Set_Var_Design_Coordinates")]
        private static partial int SetDesignCoordinates(nint face, uint count, CLong* coordinates);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Get_Var_Design_Coordinates")]
        private static partial int GetDesignCoordinates(nint face, uint count, CLong* coordinates);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Get_Var_Blend_Coordinates")]
        private static partial int GetBlendCoordinates(nint face, uint count, CLong* coordinates);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Get_Sfnt_Name_Count")]
        private static partial uint SfntNameCount(nint face);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Get_Sfnt_Name")]
        private static partial int GetSfntName(nint face, uint index, SfntName* name);

        /// <summary>One axis as FT_Get_MM_Var gives it, with FT_Get_Var_Axis_Flags's flags.</summary>
        public readonly record struct Axis(uint Tag, long Minimum, long Default, long Maximum, uint NameId, uint Flags);

        /// <summary>One named instance as FT_Get_MM_Var gives it.</summary>
        public sealed record NamedInstance(uint StyleNameId, uint PostScriptNameId, long[] Coordinates);

        /// <summary>One character map of a face as FreeType lists it; a format of -1 is one FreeType made.</summary>
        public readonly record struct CharacterMap(ushort Platform, ushort Encoding, int Format, uint Kind);

        /// <summary>A FreeType face opened from a copy of a file, which it keeps until it is disposed.</summary>
        public sealed partial class Face : IDisposable
        {
            private readonly nint _library;
            private readonly byte* _file;
            private nint _face;

            private Face(nint library, byte* file, nint face)
            {
                _library = library;
                _file = file;
                _face = face;
            }

            private FaceRecord* Record => (FaceRecord*)_face;

            /// <summary>
            /// Opens the face at <paramref name="index"/>, or gives null and FreeType's error in
            /// <paramref name="error"/>.
            /// </summary>
            public static Face? Open(ReadOnlySpan<byte> file, int index, out int error)
            {
                error = InitFreeType(out nint library);
                if (error != 0)
                {
                    return null;
                }

                byte* copy = (byte*)NativeMemory.Alloc((nuint)Math.Max(file.Length, 1));
                file.CopyTo(new Span<byte>(copy, file.Length));
                error = NewMemoryFace(library, copy, new CLong(file.Length), new CLong(index), out nint face);
                if (error != 0)
                {
                    DoneFreeType(library);
                    NativeMemory.Free(copy);
                    return null;
                }

                return new Face(library, copy, face);
            }

            public int FaceCount => (int)Record->FaceCount.Value;

            public long FaceFlags => Record->FaceFlags.Value;

            public long StyleFlags => Record->StyleFlags.Value;

            public int GlyphCount => (int)Record->GlyphCount.Value;

            public string? FamilyName => Text(Record->FamilyName);

            public string? StyleName => Text(Record->StyleName);

            public string? PostScriptName => Text(PostScriptName(_face));

            public int FixedSizeCount => Record->FixedSizeCount;

            public (long XMin, long YMin, long XMax, long YMax) Box =>
                (Record->XMin.Value, Record->YMin.Value, Record->XMax.Value, Record->YMax.Value);

            public int UnitsPerEm => Record->UnitsPerEm;

            public int Ascender => Record->Ascender;

            public int Descender => Record->Descender;

            public int Height => Record->Height;

            public int MaxAdvanceWidth => Record->MaxAdvanceWidth;

            public int MaxAdvanceHeight => Record->MaxAdvanceHeight;

            public int UnderlinePosition => Record->UnderlinePosition;

            public int UnderlineThickness => Record->UnderlineThickness;

            /// <summary>The driver that read the face: "TrueType" for glyf outlines, "CFF" for an OTTO file.</summary>
            public string? Format => Text(FontFormat(_face));

            /// <summary>The post table's italic angle as 16.16, or null where FreeType has no post table.</summary>
            public long? ItalicAngle
            {
                get
                {
                    var post = (PostScriptRecord*)SfntTable(_face, SfntPostTable);
                    return post == null ? null : post->ItalicAngle.Value;
                }
            }

            /// <summary>The character maps in FreeType's order.</summary>
            public CharacterMap[] CharacterMaps()
            {
                var maps = new CharacterMap[Record->CharacterMapCount];
                for (int i = 0; i < maps.Length; i++)
                {
                    CharacterMapRecord* map = Record->CharacterMaps[i];
                    int format = (int)CMapFormat(map).Value;
                    maps[i] = new CharacterMap(map->Platform, map->EncodingId, format, map->Encoding);
                }

                return maps;
            }

            /// <summary>The index of the character map FreeType selected, or -1 for none.</summary>
            public int SelectedCharacterMap => Record->CharacterMap == null ? -1 : CharmapIndex(Record->CharacterMap);

            /// <summary>Every name of the name table with <paramref name="nameId"/>, as raw bytes and ids.</summary>
            public List<(ushort Platform, ushort Encoding, ushort Language, byte[] Text)> Names(ushort nameId)
            {
                var names = new List<(ushort, ushort, ushort, byte[])>();
                uint count = SfntNameCount(_face);
                for (uint i = 0; i < count; i++)
                {
                    SfntName name;
                    if (GetSfntName(_face, i, &name) == 0 && name.NameId == nameId)
                    {
                        byte[] text = new Span<byte>(name.Text, (int)name.Length).ToArray();
                        names.Add((name.Platform, name.Encoding, name.Language, text));
                    }
                }

                return names;
            }

            /// <summary>FT_Get_MM_Var: FreeType's error, and the axes and named instances where it has none.</summary>
            public int Variations(out Axis[] axes, out NamedInstance[] instances)
            {
                axes = [];
                instances = [];
                int error = GetMultipleMasters(_face, out MultipleMasterRecord* master);
                if (error != 0)
                {
                    return error;
                }

                axes = new Axis[master->AxisCount];
                for (uint i = 0; i < master->AxisCount; i++)
                {
                    AxisRecord axis = master->Axes[i];
                    AxisFlags(master, i, out uint flags);
                    axes[i] = new Axis(
                        (uint)axis.Tag.Value,
                        axis.Minimum.Value,
                        axis.Default.Value,
                        axis.Maximum.Value,
                        axis.NameId,
                        flags);
                }

                instances = new NamedInstance[master->NamedStyleCount];
                for (int i = 0; i < instances.Length; i++)
                {
                    NamedStyleRecord style = master->NamedStyles[i];
                    long[] coordinates = new long[master->AxisCount];
                    for (int axis = 0; axis < coordinates.Length; axis++)
                    {
                        coordinates[axis] = style.Coordinates[axis].Value;
                    }

                    instances[i] = new NamedInstance(style.StyleNameId, style.PostScriptNameId, coordinates);
                }

                DoneMultipleMasters(_library, master);
                return 0;
            }

            /// <summary>FT_Set_Var_Design_Coordinates, 16.16 values that must fit 32 bits, as on Windows.</summary>
            public int SetDesign(ReadOnlySpan<long> coordinates)
            {
                CLong* values = stackalloc CLong[Math.Max(coordinates.Length, 1)];
                for (int i = 0; i < coordinates.Length; i++)
                {
                    values[i] = new CLong(checked((int)coordinates[i]));
                }

                return SetDesignCoordinates(_face, (uint)coordinates.Length, values);
            }

            /// <summary>FT_Get_Var_Design_Coordinates into <paramref name="coordinates"/>.</summary>
            public int GetDesign(Span<long> coordinates)
            {
                return GetCoordinates(coordinates, design: true);
            }

            /// <summary>FT_Get_Var_Blend_Coordinates into <paramref name="coordinates"/>.</summary>
            public int GetNormalized(Span<long> coordinates)
            {
                return GetCoordinates(coordinates, design: false);
            }

            private int GetCoordinates(Span<long> coordinates, bool design)
            {
                CLong* values = stackalloc CLong[Math.Max(coordinates.Length, 1)];
                int error = design
                    ? GetDesignCoordinates(_face, (uint)coordinates.Length, values)
                    : GetBlendCoordinates(_face, (uint)coordinates.Length, values);
                for (int i = 0; i < coordinates.Length; i++)
                {
                    coordinates[i] = error == 0 ? values[i].Value : 0;
                }

                return error;
            }

            public uint GlyphIndex(uint code)
            {
                return CharIndex(_face, new CULong(code));
            }

            public uint GlyphIndex(uint code, uint selector)
            {
                return CharVariantIndex(_face, new CULong(code), new CULong(selector));
            }

            /// <summary>The variation selectors the face's format 14 map has, none where it has none.</summary>
            public uint[] Selectors()
            {
                return Terminated(VariantSelectors(_face));
            }

            /// <summary>The codes the format 14 map lists for <paramref name="selector"/>.</summary>
            public uint[] CodesOf(uint selector)
            {
                return Terminated(CharsOfVariant(_face, new CULong(selector)));
            }

            private static uint[] Terminated(uint* values)
            {
                var list = new List<uint>();
                for (int i = 0; values != null && values[i] != 0; i++)
                {
                    list.Add(values[i]);
                }

                return [.. list];
            }

            public uint FirstCharacter(out uint glyph)
            {
                uint found;
                uint code = (uint)FirstChar(_face, &found).Value;
                glyph = found;
                return code;
            }

            public uint NextCharacter(uint code, out uint glyph)
            {
                uint found;
                uint next = (uint)NextChar(_face, new CULong(code), &found).Value;
                glyph = found;
                return next;
            }

            /// <summary>Loads a glyph in font units, unhinted, no bitmaps: FreeType's error, 0 for none.</summary>
            public int Load(uint glyph)
            {
                return LoadGlyph(_face, glyph, LoadInFontUnits);
            }

            public int Points => Record->Glyph->Outline.PointCount;

            public int Contours => Record->Glyph->Outline.ContourCount;

            /// <summary>The loaded outline's points, tags and contour ends, copied into the arrays given.</summary>
            public void CopyOutline(long[] x, long[] y, byte[] tags, ushort[] contourEnds)
            {
                Outline outline = Record->Glyph->Outline;
                for (int i = 0; i < outline.PointCount; i++)
                {
                    x[i] = outline.Points[i].X.Value;
                    y[i] = outline.Points[i].Y.Value;
                    tags[i] = outline.Tags[i];
                }

                for (int i = 0; i < outline.ContourCount; i++)
                {
                    contourEnds[i] = outline.Contours[i];
                }
            }

            /// <summary>The loaded glyph's metrics in font units.</summary>
            public (long Advance, long LinearAdvance, long BearingX, long BearingY, long Width, long Height) Metrics
            {
                get
                {
                    GlyphSlotRecord* slot = Record->Glyph;
                    return (
                        slot->HorizontalAdvance.Value,
                        slot->LinearHorizontalAdvance.Value,
                        slot->HorizontalBearingX.Value,
                        slot->HorizontalBearingY.Value,
                        slot->Width.Value,
                        slot->Height.Value);
                }
            }

            public void Dispose()
            {
                if (_face != 0)
                {
                    DoneFace(_face);
                    DoneFreeType(_library);
                    NativeMemory.Free(_file);
                    _face = 0;
                }
            }

            private static string? Text(byte* text)
            {
                return text == null ? null : Marshal.PtrToStringUTF8((nint)text);
            }
        }

        /// <summary>
        /// A name's bytes as FreeType's tt_name_ascii_from_utf16 and tt_name_ascii_from_other make them text: up to
        /// the first 0, each character outside printable ASCII as '?'.
        /// </summary>
        public static string Fold(ushort platform, byte[] text)
        {
            bool wide = platform is 0 or 2 or 3;
            var folded = new StringBuilder();
            int step = wide ? 2 : 1;
            for (int i = 0; i + step <= text.Length; i += step)
            {
                char unit = wide ? (char)((text[i] << 8) | text[i + 1]) : (char)text[i];
                if (unit == 0)
                {
                    break;
                }

                folded.Append(Fold(unit));
            }

            return folded.ToString();
        }

        /// <summary>Text as FreeType folds a name: what isn't printable ASCII is '?', per UTF-16 unit.</summary>
        public static string Fold(string text)
        {
            var folded = new StringBuilder(text.Length);
            foreach (char unit in text)
            {
                folded.Append(Fold(unit));
            }

            return folded.ToString();
        }

        private static char Fold(char unit)
        {
            return unit is < (char)32 or > (char)127 ? '?' : unit;
        }
    }

    /// <summary>HarfBuzz's line extents, underline and strikeout of a face at its own units.</summary>
    public static unsafe partial class HarfBuzzMetrics
    {
        private const int ReadOnly = 1;

        [StructLayout(LayoutKind.Sequential)]
        private struct FontExtents
        {
            public int Ascender;
            public int Descender;
            public int LineGap;
            public int Reserved9;
            public int Reserved8;
            public int Reserved7;
            public int Reserved6;
            public int Reserved5;
            public int Reserved4;
            public int Reserved3;
            public int Reserved2;
            public int Reserved1;
        }

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_blob_create")]
        private static partial nint BlobCreate(byte* data, uint length, int mode, nint user, nint destroy);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_blob_destroy")]
        private static partial void BlobDestroy(nint blob);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_face_create")]
        private static partial nint FaceCreate(nint blob, uint index);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_face_destroy")]
        private static partial void FaceDestroy(nint face);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_font_create")]
        private static partial nint FontCreate(nint face);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_font_destroy")]
        private static partial void FontDestroy(nint font);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_font_set_funcs_using")]
        private static partial int SetFunctionsUsing(nint font, byte* name);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_font_get_h_extents")]
        private static partial int HorizontalExtents(nint font, FontExtents* extents);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_ot_metrics_get_position")]
        private static partial int Position(nint font, uint tag, int* position);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_font_set_scale")]
        private static partial void SetScale(nint font, int xScale, int yScale);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_font_set_variations")]
        private static partial void SetVariations(nint font, Variation* variations, uint count);

        [StructLayout(LayoutKind.Sequential)]
        private struct Variation
        {
            public uint Tag;
            public float Value;
        }

        /// <summary>What HarfBuzz gives a face: each answer's bool and its values, a position left at a sentinel
        /// where HarfBuzz writes none.</summary>
        public readonly record struct Answer(
            bool HasExtents,
            int Ascender,
            int Descender,
            int LineGap,
            bool HasUnderlineSize,
            int UnderlineSize,
            bool HasUnderlineOffset,
            int UnderlineOffset,
            bool HasStrikeoutSize,
            int StrikeoutSize,
            bool HasStrikeoutOffset,
            int StrikeoutOffset);

        /// <summary>A value HarfBuzz doesn't write where it has no answer.</summary>
        public const int Untouched = int.MinValue + 7;

        public static Answer Read(byte[] file, int index)
        {
            return Read(file, index, 0, [], []);
        }

        /// <summary>
        /// HarfBuzz's answer at a scale, 0 leaving HarfBuzz's own of the face's units, and at design coordinates
        /// set by hb_font_set_variations.
        /// </summary>
        public static Answer Read(byte[] file, int index, int scale, uint[] axisTags, float[] axisValues)
        {
            fixed (byte* data = file)
            {
                nint blob = BlobCreate(data, (uint)file.Length, ReadOnly, 0, 0);
                nint face = FaceCreate(blob, (uint)index);
                nint font = FontCreate(face);
                byte* ot = stackalloc byte[] { (byte)'o', (byte)'t', 0 };
                SetFunctionsUsing(font, ot);
                if (scale != 0)
                {
                    SetScale(font, scale, scale);
                }

                if (axisTags.Length > 0)
                {
                    Variation* variations = stackalloc Variation[axisTags.Length];
                    for (int axis = 0; axis < axisTags.Length; axis++)
                    {
                        variations[axis] = new Variation { Tag = axisTags[axis], Value = axisValues[axis] };
                    }

                    SetVariations(font, variations, (uint)axisTags.Length);
                }

                FontExtents extents;
                bool hasExtents = HorizontalExtents(font, &extents) != 0;
                int underlineSize = Untouched;
                int underlineOffset = Untouched;
                int strikeoutSize = Untouched;
                int strikeoutOffset = Untouched;
                bool hasUnderlineSize = Position(font, Tag("unds"), &underlineSize) != 0;
                bool hasUnderlineOffset = Position(font, Tag("undo"), &underlineOffset) != 0;
                bool hasStrikeoutSize = Position(font, Tag("strs"), &strikeoutSize) != 0;
                bool hasStrikeoutOffset = Position(font, Tag("stro"), &strikeoutOffset) != 0;
                FontDestroy(font);
                FaceDestroy(face);
                BlobDestroy(blob);
                return new Answer(
                    hasExtents,
                    extents.Ascender,
                    extents.Descender,
                    extents.LineGap,
                    hasUnderlineSize,
                    underlineSize,
                    hasUnderlineOffset,
                    underlineOffset,
                    hasStrikeoutSize,
                    strikeoutSize,
                    hasStrikeoutOffset,
                    strikeoutOffset);
            }
        }

        private static uint Tag(string tag)
        {
            return ((uint)tag[0] << 24) | ((uint)tag[1] << 16) | ((uint)tag[2] << 8) | tag[3];
        }
    }
}
