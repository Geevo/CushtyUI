using CushtyUI.Text.Fonts.Tables;

namespace CushtyUI.Text.Fonts;

/// <summary>
/// A font's AAT tables, read once with the font (Follows HarfBuzz 14.1.0's src/hb-aat-layout.cc, Old MIT License):
/// morx in place of GSUB, kerx in place of GPOS, trak after both, and the feat and ankr tables they read.
/// </summary>
internal sealed class AatLayout
{
    private const uint StyleAttributesTag = 0x53544154;

    private AatLayout(MorphTable morph, FeatureNames names, ExtendedKerning kerning, AnchorTable anchors,
        TrackingTable tracking, bool hasStyleAttributes)
    {
        Morph = morph;
        Names = names;
        Kerning = kerning;
        Anchors = anchors;
        Tracking = tracking;
        HasStyleAttributes = hasStyleAttributes;
        DefaultMap = morph.HasData ? AatMap.CompileDefault(morph) : [];
    }

    public MorphTable Morph { get; }

    public FeatureNames Names { get; }

    public ExtendedKerning Kerning { get; }

    public AnchorTable Anchors { get; }

    public TrackingTable Tracking { get; }

    /// <summary>Whether the font has a STAT table, which the reference takes as the sign to apply trak.</summary>
    public bool HasStyleAttributes { get; }

    /// <summary>Each chain's flags where no features are asked for.</summary>
    public AatRangeFlags[][] DefaultMap { get; }

    public static AatLayout Load(ReadOnlyMemory<byte> file, SfntDirectory? directory, int glyphCount,
        int substitutionLength)
    {
        MorphTable morph = MorphTable.Load(file, directory, glyphCount, substitutionLength);
        FeatureNames names = morph.HasData ? FeatureNames.Load(file, directory, glyphCount) : FeatureNames.Empty;
        ExtendedKerning kerning = ExtendedKerning.Load(file, directory, glyphCount);
        AnchorTable anchors = kerning.HasData ? AnchorTable.Load(file, directory, glyphCount) : AnchorTable.Empty;
        TrackingTable tracking = TrackingTable.Load(file, directory, glyphCount);
        bool hasStyleAttributes = tracking.HasData && AatTables.HasStyleAttributes(
            AatTables.Find(file, directory, StyleAttributesTag), glyphCount);
        return new AatLayout(morph, names, kerning, anchors, tracking, hasStyleAttributes);
    }

    /// <summary>
    /// hb_aat_layout_remove_deleted_glyphs: the glyphs morx deleted taken out, their clusters merged into their
    /// neighbours'.
    /// </summary>
    public static void RemoveDeletedGlyphs(ShapingBuffer buffer)
    {
        if ((buffer.Scratch & ScratchFlags.Shaper0) != 0)
        {
            buffer.DeleteGlyphsInPlace(aatDeleted: true);
        }
    }
}

/// <summary>What the AAT tables share: finding a table, and the checks of tables they lean on.</summary>
internal static class AatTables
{
    /// <summary>
    /// A table's bytes, cut to the file as the reference's sub-blob is; empty where the font has none.
    /// </summary>
    public static ReadOnlyMemory<byte> Find(ReadOnlyMemory<byte> file, SfntDirectory? directory, uint tag)
    {
        if (directory is null || !directory.TryFind(tag, out SfntTable found) || found.Offset >= file.Length)
        {
            return ReadOnlyMemory<byte>.Empty;
        }

        long length = Math.Min(found.Length, file.Length - found.Offset);
        return file.Slice((int)found.Offset, (int)length);
    }

    /// <summary>
    /// SubtableGlyphCoverage::sanitize: after the subtables of a version 3 table, an offset for each to a bit for
    /// each glyph.
    /// </summary>
    public static bool SanitizeGlyphCoverage(ref AatSanitizer sanitizer, long coverage, uint subtableCount)
    {
        if (!sanitizer.CheckArray(coverage, subtableCount, 4))
        {
            return false;
        }

        uint bytes = (uint)(sanitizer.GlyphCount + 7) / 8;
        for (uint i = 0; i < subtableCount; i++)
        {
            long at = coverage + (i * 4L);
            uint offset = sanitizer.U32(at);
            if (offset == 0 || offset == 0xFFFFFFFF)
            {
                continue;
            }

            if (!sanitizer.CheckStruct(at, 4) || !sanitizer.CheckArray(coverage + offset, bytes, 1))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether STAT is one the reference would read, STAT::sanitize and has_data.</summary>
    public static bool HasStyleAttributes(ReadOnlyMemory<byte> memory, int glyphCount)
    {
        if (memory.IsEmpty)
        {
            return false;
        }

        var sanitizer = new AatSanitizer(memory.Span, glyphCount);
        uint axisCount = sanitizer.U16(6);
        uint valueCount = sanitizer.U16(12);
        long values = sanitizer.U32(14);
        if (!sanitizer.CheckStruct(0, 20) || sanitizer.U16(0) != 1 || sanitizer.U16(2) == 0 ||
            !sanitizer.CheckStruct(8, 4) || !sanitizer.CheckArray(sanitizer.U32(8), axisCount, 8) ||
            !sanitizer.CheckStruct(14, 4) || !sanitizer.CheckArray(values, valueCount, 2))
        {
            return false;
        }

        for (uint i = 0; i < valueCount; i++)
        {
            long at = values + (i * 2L);
            uint offset = sanitizer.U16(at);
            if (!sanitizer.CheckStruct(at, 2))
            {
                return false;
            }

            if (offset != 0 && !SanitizeAxisValue(ref sanitizer, values + offset))
            {
                return false;
            }
        }

        return true;
    }

    private static bool SanitizeAxisValue(ref AatSanitizer sanitizer, long value)
    {
        if (!sanitizer.CheckStruct(value, 2))
        {
            return false;
        }

        return sanitizer.U16(value) switch
        {
            1 => sanitizer.CheckStruct(value, 12),
            2 => sanitizer.CheckStruct(value, 20),
            3 => sanitizer.CheckStruct(value, 16),
            4 => sanitizer.CheckStruct(value, 8) && sanitizer.CheckArray(value + 8, sanitizer.U16(value + 2), 6),
            _ => true,
        };
    }
}
