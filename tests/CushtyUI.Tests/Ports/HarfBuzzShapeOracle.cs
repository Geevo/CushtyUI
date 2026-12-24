using System.Runtime.InteropServices;

namespace CushtyUI.Tests.Ports;

internal static partial class Oracle
{
    /// <summary>
    /// HarfBuzz's hb_shape with its own OpenType font functions, as the shaping port is compared with it: a face
    /// opened from memory once, then text shaped at a scale, pixels per em and variation coordinates.
    /// </summary>
    public sealed unsafe partial class HarfBuzzShaper : IDisposable
    {
        private const int ReadOnly = 1;
        private const int FlagBeginningOfText = 1;
        private const int FlagEndOfText = 2;

        private readonly nint _blob;
        private readonly nint _face;
        private readonly nint _font;
        private readonly nint _buffer;
        private readonly GCHandle _pin;

        [StructLayout(LayoutKind.Sequential)]
        private struct GlyphInfo
        {
            public uint Codepoint;
            public uint Mask;
            public uint Cluster;
            public uint Var1;
            public uint Var2;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct GlyphPosition
        {
            public int XAdvance;
            public int YAdvance;
            public int XOffset;
            public int YOffset;
            public uint Var;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Variation
        {
            public uint Tag;
            public float Value;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Feature
        {
            public uint Tag;
            public uint Value;
            public uint Start;
            public uint End;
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

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_font_set_scale")]
        private static partial void SetScale(nint font, int xScale, int yScale);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_font_set_ppem")]
        private static partial void SetPpem(nint font, uint xPpem, uint yPpem);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_aat_layout_has_substitution")]
        private static partial int HasMorph(nint face);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_aat_layout_has_positioning")]
        private static partial int HasExtendedKerning(nint face);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_aat_layout_has_tracking")]
        private static partial int HasTracking(nint face);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_font_set_ptem")]
        private static partial void SetPtem(nint font, float ptem);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_font_set_variations")]
        private static partial void SetVariations(nint font, Variation* variations, uint count);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_buffer_create")]
        private static partial nint BufferCreate();

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_buffer_destroy")]
        private static partial void BufferDestroy(nint buffer);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_buffer_clear_contents")]
        private static partial void BufferClear(nint buffer);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_buffer_add_utf16")]
        private static partial void BufferAddUtf16(nint buffer, char* text, int length, uint offset, int itemLength);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_buffer_set_direction")]
        private static partial void BufferSetDirection(nint buffer, int direction);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_buffer_set_script")]
        private static partial void BufferSetScript(nint buffer, uint script);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_buffer_set_language")]
        private static partial void BufferSetLanguage(nint buffer, nint language);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_language_from_string")]
        private static partial nint LanguageFromString(byte* text, int length);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_buffer_set_flags")]
        private static partial void BufferSetFlags(nint buffer, int flags);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_shape")]
        private static partial void ShapeNative(nint font, nint buffer, Feature* features, uint count);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_buffer_get_glyph_infos")]
        private static partial GlyphInfo* GetInfos(nint buffer, uint* length);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_buffer_get_glyph_positions")]
        private static partial GlyphPosition* GetPositions(nint buffer, uint* length);

        /// <summary>Opens face <paramref name="index"/> of a font file with HarfBuzz's own font functions.</summary>
        public HarfBuzzShaper(byte[] file, int index)
        {
            _pin = GCHandle.Alloc(file, GCHandleType.Pinned);
            _blob = BlobCreate((byte*)_pin.AddrOfPinnedObject(), (uint)file.Length, ReadOnly, 0, 0);
            _face = FaceCreate(_blob, (uint)index);
            _font = FontCreate(_face);
            byte* ot = stackalloc byte[] { (byte)'o', (byte)'t', 0 };
            SetFunctionsUsing(_font, ot);
            _buffer = BufferCreate();
        }

        /// <summary>One glyph as HarfBuzz gives it.</summary>
        public readonly record struct Glyph(
            uint Id, uint Cluster, int Flags, int XAdvance, int YAdvance, int XOffset, int YOffset);

        public void SetScale(int scale)
        {
            SetScale(_font, scale, scale);
        }

        /// <summary>Whether HarfBuzz reads the face's morx (or mort), kerx and trak, each as a bit from 1.</summary>
        public int AatTables()
        {
            return (HasMorph(_face) != 0 ? 1 : 0) | (HasExtendedKerning(_face) != 0 ? 2 : 0) |
                (HasTracking(_face) != 0 ? 4 : 0);
        }

        /// <summary>The point size trak reads its tracking at, as hb_font_set_ptem; 0 for none.</summary>
        public void SetPointSize(float points)
        {
            SetPtem(_font, points);
        }

        public void SetPpem(int ppem)
        {
            SetPpem(_font, (uint)ppem, (uint)ppem);
        }

        /// <summary>Sets design coordinates, as hb_font_set_variations; none returns to the default instance.</summary>
        public void SetVariations(ReadOnlySpan<uint> tags, ReadOnlySpan<float> values)
        {
            Variation* variations = stackalloc Variation[Math.Max(1, tags.Length)];
            for (int axis = 0; axis < tags.Length; axis++)
            {
                variations[axis] = new Variation { Tag = tags[axis], Value = values[axis] };
            }

            SetVariations(_font, variations, (uint)tags.Length);
        }

        /// <summary>
        /// Shapes <paramref name="text"/> in the direction and script given (HarfBuzz's own numbers and tags), with
        /// no language, the start and end of the text marked, and features as (tag, value, start, end).
        /// </summary>
        public Glyph[] Shape(string text, int direction, uint script, string? language,
            ReadOnlySpan<(uint Tag, uint Value, uint Start, uint End)> features)
        {
            BufferClear(_buffer);
            fixed (char* chars = text)
            {
                BufferAddUtf16(_buffer, chars, text.Length, 0, text.Length);
            }

            BufferSetDirection(_buffer, direction);
            BufferSetScript(_buffer, script);
            if (language is not null)
            {
                byte* bytes = stackalloc byte[language.Length + 1];
                for (int i = 0; i < language.Length; i++)
                {
                    bytes[i] = (byte)language[i];
                }

                BufferSetLanguage(_buffer, LanguageFromString(bytes, language.Length));
            }

            BufferSetFlags(_buffer, FlagBeginningOfText | FlagEndOfText);
            Feature* native = stackalloc Feature[Math.Max(1, features.Length)];
            for (int i = 0; i < features.Length; i++)
            {
                native[i] = new Feature
                {
                    Tag = features[i].Tag,
                    Value = features[i].Value,
                    Start = features[i].Start,
                    End = features[i].End,
                };
            }

            ShapeNative(_font, _buffer, native, (uint)features.Length);
            uint length;
            GlyphInfo* infos = GetInfos(_buffer, &length);
            GlyphPosition* positions = GetPositions(_buffer, &length);
            var glyphs = new Glyph[length];
            for (int i = 0; i < length; i++)
            {
                glyphs[i] = new Glyph(infos[i].Codepoint, infos[i].Cluster, (int)(infos[i].Mask & 7),
                    positions[i].XAdvance, positions[i].YAdvance, positions[i].XOffset, positions[i].YOffset);
            }

            return glyphs;
        }

        /// <summary>
        /// Shapes as <see cref="Shape"/> does with no features, and gives only the number of glyphs, so that a
        /// timing counts hb_shape and not the copying out.
        /// </summary>
        public int ShapeOnly(string text, int direction, uint script)
        {
            BufferClear(_buffer);
            fixed (char* chars = text)
            {
                BufferAddUtf16(_buffer, chars, text.Length, 0, text.Length);
            }

            BufferSetDirection(_buffer, direction);
            BufferSetScript(_buffer, script);
            BufferSetFlags(_buffer, FlagBeginningOfText | FlagEndOfText);
            ShapeNative(_font, _buffer, null, 0);
            uint length;
            GetInfos(_buffer, &length);
            return (int)length;
        }

        public void Dispose()
        {
            BufferDestroy(_buffer);
            FontDestroy(_font);
            FaceDestroy(_face);
            BlobDestroy(_blob);
            _pin.Free();
        }
    }
}
