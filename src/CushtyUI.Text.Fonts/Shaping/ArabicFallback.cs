using System.Buffers.Binary;

namespace CushtyUI.Text.Fonts;

/// <summary>
/// Arabic shaped on a font with no joining forms in GSUB: the forms and ligatures made as GSUB lookups from the
/// Unicode presentation forms the font's cmap has, or on Windows from a font that looks encoded in Windows-1256, and
/// applied after 'rlig' (Follows HarfBuzz 14.1.0's src/hb-ot-shaper-arabic-fallback.hh, Old MIT License).
/// </summary>
internal static partial class ArabicFallback
{
    private const uint InitialTag = 0x696E6974;
    private const uint MedialTag = 0x6D656469;
    private const uint FinalTag = 0x66696E61;
    private const uint IsolatedTag = 0x69736F6C;
    private const uint RequiredLigaturesTag = 0x726C6967;

    // The lookups' kinds, the third and fourth of which are 'rlig' made from the ligature tables.
    private const int ThreeLetterLookup = 4;
    private const int TwoLetterLookup = 5;
    private const int MarkLookup = 6;

    /// <summary>
    /// arabic_fallback_features: the features of the lookups in the order they are applied, the forms in the order
    /// of <see cref="Forms"/>' columns, then 'rlig' for each ligature table.
    /// </summary>
    private static ReadOnlySpan<uint> FeatureTags =>
    [
        InitialTag, MedialTag, FinalTag, IsolatedTag, RequiredLigaturesTag, RequiredLigaturesTag,
        RequiredLigaturesTag,
    ];

    /// <summary>
    /// arabic_fallback_plan_create: the lookups for <paramref name="font"/>, from its presentation forms or, failing
    /// those, as a Windows-1256 font; null where neither gives one.
    /// </summary>
    public static ArabicFallbackPlan? Create(ShapePlan plan, ShapingFont font)
    {
        ReadOnlySpan<byte> data = font.Face.FileSpan;
        var writer = new LookupListWriter(FeatureTags.Length);
        var masks = new uint[FeatureTags.Length];
        int count = 0;
        for (int i = 0; i < FeatureTags.Length; i++)
        {
            uint mask = plan.Get1Mask(FeatureTags[i]);
            if (mask != 0 && WriteLookup(writer, font, data, i))
            {
                masks[count++] = mask;
            }
        }

        if (count == 0 && OperatingSystem.IsWindows())
        {
            return Windows1256.Create(plan, font);
        }

        return count == 0 ? null : new ArabicFallbackPlan(masks.AsSpan(0, count).ToArray(), writer.Finish());
    }

    /// <summary>
    /// arabic_fallback_shape, the pause after 'rlig': where the plan wants the fallback, its lookups applied; true
    /// then, as the buffer's glyphs may have changed.
    /// </summary>
    public static bool Shape(ShapePlan plan, ShapingFont font, ShapingBuffer buffer)
    {
        if (plan.ShaperData is not ArabicShaper.ArabicPlan { DoFallback: true } arabic)
        {
            return false;
        }

        arabic.Fallback?.Apply(font, buffer);
        return true;
    }

    // arabic_fallback_synthesize_lookup: lookup kind of FeatureTags' index, written where it has any glyph.
    private static bool WriteLookup(LookupListWriter writer, ShapingFont font, ReadOnlySpan<byte> data, int kind)
    {
        return kind switch
        {
            ThreeLetterLookup => WriteLigatures(writer, font, data, ThreeLigatures, 2, LookupFlags.IgnoreMarks),
            TwoLetterLookup => WriteLigatures(writer, font, data, Ligatures, 1, LookupFlags.IgnoreMarks),
            MarkLookup => WriteLigatures(writer, font, data, MarkLigatures, 1, 0),
            _ => WriteForms(writer, font, data, kind),
        };
    }

    // arabic_fallback_synthesize_lookup_single: each letter's glyph to the glyph of its form in column `form`.
    private static bool WriteForms(LookupListWriter writer, ShapingFont font, ReadOnlySpan<byte> data, int form)
    {
        int letters = (int)(FormsLast - FormsFirst + 1);
        var glyphs = new ushort[letters];
        var substitutes = new ushort[letters];
        int count = 0;
        for (uint letter = FormsFirst; letter <= FormsLast; letter++)
        {
            uint shaped = Forms[(int)((letter - FormsFirst) * 4) + form];
            if (shaped == 0 || !font.TryGetNominalGlyph(data, letter, out uint letterGlyph) ||
                !font.TryGetNominalGlyph(data, shaped, out uint shapedGlyph) || letterGlyph == shapedGlyph ||
                letterGlyph > 0xFFFF || shapedGlyph > 0xFFFF)
            {
                continue;
            }

            glyphs[count] = (ushort)letterGlyph;
            substitutes[count] = (ushort)shapedGlyph;
            count++;
        }

        if (count == 0)
        {
            return false;
        }

        StableSort(glyphs.AsSpan(0, count), substitutes.AsSpan(0, count));
        int lookup = writer.BeginLookup(1, LookupFlags.IgnoreMarks, 1);
        writer.Subtable(lookup, 0);
        writer.SingleSubtable(glyphs.AsSpan(0, count), substitutes.AsSpan(0, count));
        return true;
    }

    /// <summary>
    /// arabic_fallback_synthesize_lookup_ligature: the ligatures of a table whose rows are a first letter, the count
    /// of its ligatures and each one's <paramref name="components"/> other letters and itself.
    /// </summary>
    private static bool WriteLigatures(LookupListWriter writer, ShapingFont font, ReadOnlySpan<byte> data,
        ReadOnlySpan<ushort> table, int components, int lookupFlags)
    {
        // The table's length bounds each count: its rows, ligatures and their components.
        var firstGlyphs = new ushort[table.Length];
        var rows = new ushort[table.Length];
        int firsts = 0;
        for (int row = 0; row < table.Length; row += 2 + (table[row + 1] * (components + 1)))
        {
            if (font.TryGetNominalGlyph(data, table[row], out uint first))
            {
                firstGlyphs[firsts] = (ushort)first;
                rows[firsts] = (ushort)row;
                firsts++;
            }
        }

        StableSort(firstGlyphs.AsSpan(0, firsts), rows.AsSpan(0, firsts));
        var perFirst = new ushort[firsts];
        var ligatures = new ushort[table.Length];
        var componentList = new ushort[table.Length];
        int ligatureCount = 0;
        int componentCount = 0;
        for (int i = 0; i < firsts; i++)
        {
            int row = rows[i];
            for (int ligature = 0; ligature < table[row + 1]; ligature++)
            {
                int entry = row + 2 + (ligature * (components + 1));
                if (!font.TryGetNominalGlyph(data, table[entry + components], out uint ligatureGlyph))
                {
                    continue;
                }

                // As HarfBuzz, the components found before one that isn't stay in the list, and the ligatures after
                // take theirs from where the list has got to.
                bool matched = true;
                for (int j = 0; j < components; j++)
                {
                    uint component = table[entry + j];
                    if (component == 0 || !font.TryGetNominalGlyph(data, component, out uint componentGlyph))
                    {
                        matched = false;
                        break;
                    }

                    componentList[componentCount++] = (ushort)componentGlyph;
                }

                if (!matched)
                {
                    continue;
                }

                ligatures[ligatureCount++] = (ushort)ligatureGlyph;
                perFirst[i]++;
            }
        }

        if (ligatureCount == 0)
        {
            return false;
        }

        int lookup = writer.BeginLookup(4, lookupFlags, 1);
        writer.Subtable(lookup, 0);
        writer.LigatureSubtable(firstGlyphs.AsSpan(0, firsts), perFirst, ligatures.AsSpan(0, ligatureCount),
            components, componentList.AsSpan(0, componentCount));
        return true;
    }

    // hb_stable_sort: an insertion sort of the glyphs, the other array's items moved with theirs.
    private static void StableSort(Span<ushort> glyphs, Span<ushort> with)
    {
        for (int i = 1; i < glyphs.Length; i++)
        {
            int target = i;
            while (target > 0 && glyphs[target - 1] > glyphs[i])
            {
                target--;
            }

            if (target == i)
            {
                continue;
            }

            ushort glyph = glyphs[i];
            ushort item = with[i];
            glyphs[target..i].CopyTo(glyphs[(target + 1)..]);
            with[target..i].CopyTo(with[(target + 1)..]);
            glyphs[target] = glyph;
            with[target] = item;
        }
    }

    /// <summary>
    /// Writes a GSUB table of no scripts or features and lookups added one at a time, each of one subtable, laid out
    /// as HarfBuzz serializes them: the formats it picks for the subtables and coverages and their ranges.
    /// </summary>
    internal sealed class LookupListWriter
    {
        // The header's version and offsets, the empty script and feature lists, then the lookup list.
        private const int ListsAt = 10;
        private const int LookupListAt = 12;

        private byte[] _bytes = new byte[1024];
        private int _length;
        private int _lookups;

        public LookupListWriter(int capacity)
        {
            U16(1);
            U16(0);
            U16(ListsAt);
            U16(ListsAt);
            U16(LookupListAt);
            U16(0);
            U16(0);
            for (int i = 0; i < capacity; i++)
            {
                U16(0);
            }
        }

        /// <summary>The table, with the lookups written so far.</summary>
        public LayoutTable Finish()
        {
            Set16(LookupListAt, _lookups);
            return LayoutTable.FromData(_bytes.AsMemory(0, _length), isPositioning: false);
        }

        /// <summary>A lookup whose subtables are to follow, set in turn by <see cref="Subtable"/>.</summary>
        public int BeginLookup(int type, int flags, int subtables)
        {
            int lookup = _length;
            Set16(LookupListAt + 2 + (_lookups * 2), lookup - LookupListAt);
            _lookups++;
            U16(type);
            U16(flags);
            U16(subtables);
            for (int i = 0; i < subtables; i++)
            {
                U16(0);
            }

            return lookup;
        }

        /// <summary>Subtable <paramref name="index"/> of a lookup: what is written next.</summary>
        public void Subtable(int lookup, int index) => Set16(lookup + 6 + (index * 2), _length - lookup);

        /// <summary>SingleSubst::serialize: format 1 where every glyph moves by one delta, else 2.</summary>
        public void SingleSubtable(ReadOnlySpan<ushort> glyphs, ReadOnlySpan<ushort> substitutes)
        {
            int subtable = _length;
            int delta = (substitutes[0] - glyphs[0]) & 0xFFFF;
            bool oneDelta = true;
            for (int i = 1; i < glyphs.Length; i++)
            {
                oneDelta &= ((substitutes[i] - glyphs[i]) & 0xFFFF) == delta;
            }

            U16(oneDelta ? 1 : 2);
            int coverageField = _length;
            U16(0);
            if (oneDelta)
            {
                U16(delta);
            }
            else
            {
                U16(glyphs.Length);
                foreach (ushort substitute in substitutes)
                {
                    U16(substitute);
                }
            }

            Set16(coverageField, _length - subtable);
            Coverage(glyphs);
        }

        /// <summary>
        /// LigatureSubstFormat1::serialize: for each first glyph a set of its count of ligatures, each with
        /// <paramref name="components"/> glyphs taken in turn from <paramref name="componentList"/>.
        /// </summary>
        public void LigatureSubtable(ReadOnlySpan<ushort> firstGlyphs, ReadOnlySpan<ushort> perFirst,
            ReadOnlySpan<ushort> ligatures, int components, ReadOnlySpan<ushort> componentList)
        {
            int subtable = _length;
            U16(1);
            int coverageField = _length;
            U16(0);
            U16(firstGlyphs.Length);
            int setFields = _length;
            for (int i = 0; i < firstGlyphs.Length; i++)
            {
                U16(0);
            }

            int ligature = 0;
            int component = 0;
            for (int i = 0; i < firstGlyphs.Length; i++)
            {
                int set = _length;
                Set16(setFields + (i * 2), set - subtable);
                U16(perFirst[i]);
                int ligatureFields = _length;
                for (int entry = 0; entry < perFirst[i]; entry++)
                {
                    U16(0);
                }

                for (int entry = 0; entry < perFirst[i]; entry++)
                {
                    Set16(ligatureFields + (entry * 2), _length - set);
                    U16(ligatures[ligature++]);
                    int taken = Math.Min(components, componentList.Length - component);
                    U16(taken + 1);
                    for (int j = 0; j < taken; j++)
                    {
                        U16(componentList[component++]);
                    }
                }
            }

            Set16(coverageField, _length - subtable);
            Coverage(firstGlyphs);
        }

        /// <summary>
        /// Coverage::serialize: format 1, a list, unless the glyphs make fewer than a third as many runs, then 2,
        /// the runs. A glyph listed twice starts a run of its own, as in HarfBuzz; the runs are in order already.
        /// </summary>
        private void Coverage(ReadOnlySpan<ushort> glyphs)
        {
            int ranges = 0;
            uint last = unchecked((uint)-2);
            foreach (ushort glyph in glyphs)
            {
                if (last + 1 != glyph)
                {
                    ranges++;
                }

                last = glyph;
            }

            if (glyphs.Length <= ranges * 3)
            {
                U16(1);
                U16(glyphs.Length);
                foreach (ushort glyph in glyphs)
                {
                    U16(glyph);
                }

                return;
            }

            U16(2);
            U16(ranges);
            last = unchecked((uint)-2);
            int lastField = 0;
            for (int i = 0; i < glyphs.Length; i++)
            {
                if (last + 1 != glyphs[i])
                {
                    U16(glyphs[i]);
                    lastField = _length;
                    U16(glyphs[i]);
                    U16(i);
                }

                Set16(lastField, glyphs[i]);
                last = glyphs[i];
            }
        }

        private void U16(int value)
        {
            if (_length + 2 > _bytes.Length)
            {
                Array.Resize(ref _bytes, _bytes.Length * 2);
            }

            BinaryPrimitives.WriteUInt16BigEndian(_bytes.AsSpan(_length), (ushort)value);
            _length += 2;
        }

        private void Set16(int at, int value)
        {
            BinaryPrimitives.WriteUInt16BigEndian(_bytes.AsSpan(at), (ushort)value);
        }
    }
}

/// <summary>arabic_fallback_plan_t: the lookups made for a font, each with the mask of its feature.</summary>
internal sealed class ArabicFallbackPlan(uint[] masks, LayoutTable table)
{
    /// <summary>
    /// arabic_fallback_plan_shape: each lookup over the buffer, where its feature's mask is set; one whose glyphs the
    /// buffer surely hasn't is passed over, which changes nothing.
    /// </summary>
    public void Apply(ShapingFont font, ShapingBuffer buffer)
    {
        ReadOnlySpan<byte> data = table.Data;
        var context = new ApplyContext(data, font, buffer, isPositioning: false);
        context.Table = table;
        for (int i = 0; i < masks.Length; i++)
        {
            LayoutLookup? lookup = table.Lookup(data, i);
            if (lookup is null || !lookup.Digest.MayIntersect(buffer.Digest))
            {
                continue;
            }

            context.SetLookupMask(masks[i], initIterators: false);
            if (lookup.Subtables[0].Type == 1)
            {
                ApplySingle(ref context, lookup, data);
            }
            else
            {
                LayoutApply.ApplyString(ref context, lookup);
            }
        }
    }

    /// <summary>
    /// apply_string for a lookup of single substitutions, which change glyphs only where they are: at each glyph
    /// the lookup sees, the first subtable that covers it, as the walk with an output buffer would give.
    /// </summary>
    private static void ApplySingle(ref ApplyContext context, LayoutLookup lookup, ReadOnlySpan<byte> data)
    {
        ShapingBuffer buffer = context.Buffer;
        context.SetLookupProps(lookup.Props);
        GlyphInfo[] info = buffer.Info;
        LookupSubtable[] subtables = lookup.Subtables;
        for (int i = 0; i < buffer.Length; i++)
        {
            uint glyph = info[i].Codepoint;
            if (!lookup.Digest.MayHave(glyph) || (info[i].Mask & context.LookupMask) == 0 ||
                !context.CheckGlyphProperty(info[i], context.LookupProps))
            {
                continue;
            }

            foreach (LookupSubtable subtable in subtables)
            {
                int index = subtable.Digest.MayHave(glyph) ? subtable.Coverage.Index(data, glyph) : OpenType.NotCovered;
                if (index == OpenType.NotCovered)
                {
                    continue;
                }

                int at = subtable.Offset;
                bool oneDelta = OpenType.U16(data, at) == 1;
                if (!oneDelta && index >= OpenType.U16(data, at + 4))
                {
                    continue;
                }

                uint substitute = oneDelta
                    ? unchecked(glyph + (uint)OpenType.S16(data, at + 4)) & 0xFFFF
                    : OpenType.U16(data, at + 6 + (index * 2));
                buffer.Index = i;
                context.ReplaceGlyphInPlace(substitute);
                break;
            }
        }

        buffer.Index = 0;
    }
}
