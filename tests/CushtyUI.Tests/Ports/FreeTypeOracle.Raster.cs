using System.Runtime.InteropServices;
using CushtyUI.Text.Fonts;

namespace CushtyUI.Tests.Ports;

internal static partial class Oracle
{
    /// <summary>
    /// FreeType as the font tests bind it: a face loaded from memory, a glyph loaded into its slot and rendered by
    /// FT_Render_Glyph, or an outline of the tests' own put into the slot (or given to FT_Outline_Get_Bitmap) to
    /// be rendered the same way. Every face has a library of its own, so tests that run together share nothing.
    /// </summary>
    public static unsafe partial class FreeType
    {
        public const int LoadNoHinting = 0x2;
        public const int LoadNoBitmap = 0x8;
        public const int LoadTargetLight = 1 << 16;
        public const int OutlineEvenOddFill = 0x2;
        public const int OutlineOverlap = 0x40;

        // FT_IMAGE_TAG('o', 'u', 't', 'l') for FT_GLYPH_FORMAT_OUTLINE.
        private const int FormatOutline = 0x6F75746C;
        private const byte PixelModeGray = 2;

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

        [StructLayout(LayoutKind.Sequential)]
        private struct Bitmap
        {
            public uint Rows;
            public uint Width;
            public int Pitch;
            public byte* Buffer;
            public ushort NumGrays;
            public byte PixelMode;
            public byte PaletteMode;
            public nint Palette;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct OutlineRec
        {
            public short ContourCount;
            public short PointCount;
            public Vector* Points;
            public byte* Tags;
            public short* Contours;
            public int Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SlotRec
        {
            public nint Library;
            public nint Face;
            public nint Next;
            public uint GlyphIndex;
            public nint GenericData;
            public nint GenericFinalizer;
            public CLong MetricsWidth;
            public CLong MetricsHeight;
            public CLong HoriBearingX;
            public CLong HoriBearingY;
            public CLong HoriAdvance;
            public CLong VertBearingX;
            public CLong VertBearingY;
            public CLong VertAdvance;
            public CLong LinearHoriAdvance;
            public CLong LinearVertAdvance;
            public Vector Advance;
            public int Format;
            public Bitmap Bitmap;
            public int BitmapLeft;
            public int BitmapTop;
            public OutlineRec Outline;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SizeRec
        {
            public nint Face;
            public nint GenericData;
            public nint GenericFinalizer;
            public ushort XPpem;
            public ushort YPpem;
            public CLong XScale;
            public CLong YScale;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FaceRec
        {
            public CLong FaceCount;
            public CLong FaceIndex;
            public CLong FaceFlags;
            public CLong StyleFlags;
            public CLong GlyphCount;
            public nint FamilyName;
            public nint StyleName;
            public int FixedSizeCount;
            public nint AvailableSizes;
            public int CharmapCount;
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
            public SlotRec* Glyph;
            public SizeRec* Size;
        }

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Init_FreeType")]
        private static partial int InitFreeType(nint* library);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Done_FreeType")]
        private static partial int DoneFreeType(nint library);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_New_Memory_Face")]
        private static partial int NewMemoryFace(nint library, byte* data, CLong size, CLong index, nint* face);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Done_Face")]
        private static partial int DoneFace(nint face);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Set_Char_Size")]
        private static partial int SetCharSize(nint face, CLong width, CLong height, uint horizontal, uint vertical);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Set_Transform")]
        private static partial void SetTransform(nint face, Matrix* matrix, Vector* delta);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Load_Glyph")]
        private static partial int LoadGlyph(nint face, uint glyph, int flags);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Render_Glyph")]
        private static partial int RenderGlyph(SlotRec* slot, int mode);

        [LibraryImport(FreeTypeLibrary, EntryPoint = "FT_Outline_Get_Bitmap")]
        private static partial int OutlineGetBitmap(nint library, OutlineRec* outline, Bitmap* bitmap);

        /// <summary>What FT_Render_Glyph made: its error, where the bitmap lies and its coverage, row by row.</summary>
        public sealed record Rendering(int Error, int Left, int Top, int Width, int Rows, byte[] Pixels);

        /// <summary>
        /// The slot's metrics, linear advance and advance after a load, in 26.6 pixels and the linear advance in
        /// 16.16.
        /// </summary>
        public readonly record struct SlotMetrics(
            long Width, long Height, long BearingX, long BearingY, long HoriAdvance, long LinearHoriAdvance,
            long AdvanceX);

        /// <summary>A glyph's outline as the slot holds it, copied out.</summary>
        public sealed record LoadedOutline(
            OutlinePoint[] Points, byte[] Tags, int[] ContourEnds, int Flags, int Ppem);

        public static Face? Open(string path)
        {
            return Open(File.ReadAllBytes(path));
        }

        public static Face? Open(byte[] font, int index = 0)
        {
            var face = new Face(font, index);
            if (face.Handle == 0)
            {
                face.Dispose();
                return null;
            }

            return face;
        }

        public sealed class Face : IDisposable
        {
            private readonly nint _library;
            private readonly byte* _memory;
            private OutlineRec _original;
            private readonly List<nint> _owned = [];
            private bool _outlineReplaced;

            internal Face(byte[] font, int index)
            {
                nint library;
                if (InitFreeType(&library) != 0)
                {
                    return;
                }

                _library = library;
                _memory = (byte*)NativeMemory.Alloc((nuint)font.Length);
                font.CopyTo(new Span<byte>(_memory, font.Length));
                nint face;
                if (NewMemoryFace(_library, _memory, new CLong(font.Length), new CLong(index), &face) != 0)
                {
                    return;
                }

                Handle = face;
            }

            public nint Handle { get; }

            private FaceRec* Record => (FaceRec*)Handle;

            public int GlyphCount => (int)Record->GlyphCount.Value;

            /// <summary>The size's x_ppem, which the bitmap's size limit follows.</summary>
            public int Ppem => Record->Size->XPpem;

            /// <summary>The size's 16.16 scales from font units to 26.6 pixels, FT_Size_Metrics' x_scale.</summary>
            public long XScale => Record->Size->XScale.Value;

            /// <summary>The size's y_scale.</summary>
            public long YScale => Record->Size->YScale.Value;

            public int FaceCount => (int)Record->FaceCount.Value;

            /// <summary>The slot's metrics as the last load left them.</summary>
            public SlotMetrics Metrics
            {
                get
                {
                    SlotRec* slot = Record->Glyph;
                    return new SlotMetrics(
                        slot->MetricsWidth.Value,
                        slot->MetricsHeight.Value,
                        slot->HoriBearingX.Value,
                        slot->HoriBearingY.Value,
                        slot->HoriAdvance.Value,
                        slot->LinearHoriAdvance.Value,
                        slot->Advance.X.Value);
                }
            }

            public bool SetPixelSize(double pixels)
            {
                CLong size = new((nint)Math.Round(pixels * 64));
                return SetCharSize(Handle, new CLong(0), size, 72, 72) == 0;
            }

            public void SetTransform(long xx, long xy, long yx, long yy, long deltaX, long deltaY)
            {
                var matrix = new Matrix
                {
                    XX = new CLong((nint)xx),
                    XY = new CLong((nint)xy),
                    YX = new CLong((nint)yx),
                    YY = new CLong((nint)yy),
                };
                var delta = new Vector { X = new CLong((nint)deltaX), Y = new CLong((nint)deltaY) };
                Oracle.FreeType.SetTransform(Handle, &matrix, &delta);
            }

            public void ClearTransform()
            {
                Oracle.FreeType.SetTransform(Handle, null, null);
            }

            public int Load(uint glyph, int flags)
            {
                RestoreOutline();
                return LoadGlyph(Handle, glyph, flags);
            }

            /// <summary>Whether the slot holds an outline (not a bitmap), loaded and not yet rendered.</summary>
            public bool HasOutline => Record->Glyph->Format == FormatOutline;

            public LoadedOutline CopyOutline()
            {
                OutlineRec outline = Record->Glyph->Outline;
                int pointCount = outline.PointCount;
                var points = new OutlinePoint[pointCount];
                var tags = new byte[pointCount];
                for (int point = 0; point < pointCount; point++)
                {
                    Vector at = outline.Points[point];
                    points[point] = new OutlinePoint((int)at.X.Value, (int)at.Y.Value);
                    tags[point] = outline.Tags[point];
                }

                var ends = new int[outline.ContourCount];
                for (int contour = 0; contour < ends.Length; contour++)
                {
                    ends[contour] = outline.Contours[contour];
                }

                return new LoadedOutline(points, tags, ends, outline.Flags, Ppem);
            }

            /// <summary>FT_Render_Glyph alone, nothing copied: what a timing measures.</summary>
            public int RenderOnly()
            {
                return RenderGlyph(Record->Glyph, 0);
            }

            /// <summary>FT_Render_Glyph in the normal mode on what the slot holds.</summary>
            public Rendering Render()
            {
                SlotRec* slot = Record->Glyph;
                int error = RenderGlyph(slot, 0);
                if (error != 0)
                {
                    return new Rendering(error, 0, 0, 0, 0, []);
                }

                int width = (int)slot->Bitmap.Width;
                int rows = (int)slot->Bitmap.Rows;
                var pixels = new byte[width * rows];
                for (int row = 0; row < rows; row++)
                {
                    new ReadOnlySpan<byte>(slot->Bitmap.Buffer + (row * slot->Bitmap.Pitch), width)
                        .CopyTo(pixels.AsSpan(row * width, width));
                }

                return new Rendering(0, slot->BitmapLeft, slot->BitmapTop, width, rows, pixels);
            }

            /// <summary>
            /// Puts an outline of the tests' own in the slot, as if loaded, and renders it as FT_Render_Glyph does. A
            /// glyph with an outline must have been loaded first, so the slot is one of an outline's.
            /// </summary>
            public Rendering RenderOutline(
                ReadOnlySpan<OutlinePoint> points, ReadOnlySpan<byte> tags, ReadOnlySpan<int> ends, int flags)
            {
                SlotRec* slot = Record->Glyph;
                OutlineRec outline = Build(points, tags, ends, flags);
                _original = slot->Outline;
                slot->Outline = outline;
                slot->Format = FormatOutline;
                _outlineReplaced = true;
                Rendering rendering = Render();
                slot->Format = FormatOutline;
                Free();
                return rendering;
            }

            /// <summary>FT_Outline_Get_Bitmap into a bitmap that holds <paramref name="fill"/> to begin with.</summary>
            public (int Error, byte[] Bytes) GetBitmap(
                ReadOnlySpan<OutlinePoint> points, ReadOnlySpan<byte> tags, ReadOnlySpan<int> ends, int flags,
                int width, int rows, int pitch, byte fill)
            {
                OutlineRec outline = Build(points, tags, ends, flags);
                var bytes = new byte[Math.Max(1, rows * pitch)];
                Array.Fill(bytes, fill);
                int error;
                fixed (byte* buffer = bytes)
                {
                    var bitmap = new Bitmap
                    {
                        Rows = (uint)rows,
                        Width = (uint)width,
                        Pitch = pitch,
                        Buffer = buffer,
                        NumGrays = 256,
                        PixelMode = PixelModeGray,
                    };
                    error = OutlineGetBitmap(_library, &outline, &bitmap);
                }

                Free();
                return (error, bytes);
            }

            private OutlineRec Build(
                ReadOnlySpan<OutlinePoint> points, ReadOnlySpan<byte> tags, ReadOnlySpan<int> ends, int flags)
            {
                Free();
                var outline = new OutlineRec
                {
                    ContourCount = (short)ends.Length,
                    PointCount = (short)points.Length,
                    Points = (Vector*)Allocate(Math.Max(1, points.Length) * sizeof(Vector)),
                    Tags = (byte*)Allocate(Math.Max(1, points.Length)),
                    Contours = (short*)Allocate(Math.Max(1, ends.Length) * sizeof(short)),
                    Flags = flags,
                };
                for (int point = 0; point < points.Length; point++)
                {
                    outline.Points[point] = new Vector
                    {
                        X = new CLong(points[point].X),
                        Y = new CLong(points[point].Y),
                    };
                    outline.Tags[point] = tags[point];
                }

                for (int contour = 0; contour < ends.Length; contour++)
                {
                    outline.Contours[contour] = (short)ends[contour];
                }

                return outline;
            }

            private void* Allocate(int bytes)
            {
                void* memory = NativeMemory.AllocZeroed((nuint)bytes);
                _owned.Add((nint)memory);
                return memory;
            }

            private void Free()
            {
                foreach (nint memory in _owned)
                {
                    NativeMemory.Free((void*)memory);
                }

                _owned.Clear();
                RestoreOutline();
            }

            private void RestoreOutline()
            {
                if (_outlineReplaced && Handle != 0)
                {
                    Record->Glyph->Outline = _original;
                    _outlineReplaced = false;
                }
            }

            public void Dispose()
            {
                Free();
                if (Handle != 0)
                {
                    DoneFace(Handle);
                }

                if (_library != 0)
                {
                    DoneFreeType(_library);
                }

                if (_memory != null)
                {
                    NativeMemory.Free(_memory);
                }
            }
        }
    }
}
