namespace CushtyUI.Text.Fonts;

/// <summary>
/// The syllable work the Indic, Khmer, Myanmar and USE shapers share (Follows HarfBuzz 14.1.0's
/// src/hb-ot-shaper-syllabic.cc and src/hb-ot-shaper-vowel-constraints.cc, Old MIT License): finding syllables
/// with a machine, a dotted circle where a syllable is broken, and one between an independent vowel and a sign
/// that would make it look like another vowel.
/// </summary>
internal static class Syllables
{
    private const uint DottedCircle = 0x25CC;

    /// <summary>The end of the syllable that starts at <paramref name="start"/>, foreach_syllable's step.</summary>
    public static int NextSyllable(ShapingBuffer buffer, int start)
    {
        GlyphInfo[] info = buffer.Info;
        int count = buffer.Length;
        if (start >= count)
        {
            return start;
        }

        byte syllable = info[start].Syllable;
        while (++start < count && syllable == info[start].Syllable)
        {
        }

        return start;
    }

    /// <summary>Finds the syllables of the buffer by the shaper category of each glyph.</summary>
    public static void Find<TMachine>(ShapingBuffer buffer)
        where TMachine : SyllableMachine.ITables
    {
        int count = buffer.Length;
        if (buffer.MachineCategories.Length < count)
        {
            buffer.MachineCategories = new byte[count];
            buffer.MachineGlyphs = new int[count + 1];
        }

        GlyphInfo[] info = buffer.Info;
        byte[] categories = buffer.MachineCategories;
        int[] glyphs = buffer.MachineGlyphs;
        for (int i = 0; i < count; i++)
        {
            categories[i] = info[i].ShaperCategory;
            glyphs[i] = i;
        }

        glyphs[count] = count;
        SyllableMachine.Find<TMachine>(buffer, categories.AsSpan(0, count), glyphs.AsSpan(0, count + 1));
    }

    /// <summary>
    /// Finds the syllables of the buffer for the USE: its machine skips the default ignorables that are CGJ and
    /// a ZWNJ that a mark follows, which go into the syllable around them.
    /// </summary>
    public static void FindUse(ShapingBuffer buffer, byte ignorable, byte zwnj)
    {
        int count = buffer.Length;
        if (buffer.MachineCategories.Length < count)
        {
            buffer.MachineCategories = new byte[count];
            buffer.MachineGlyphs = new int[count + 1];
        }

        GlyphInfo[] info = buffer.Info;
        byte[] categories = buffer.MachineCategories;
        int[] glyphs = buffer.MachineGlyphs;
        int kept = 0;
        for (int i = 0; i < count; i++)
        {
            byte category = info[i].ShaperCategory;
            if (category == ignorable || (category == zwnj && IsMarkNext(info, i, count, ignorable)))
            {
                continue;
            }

            categories[kept] = category;
            glyphs[kept] = i;
            kept++;
        }

        glyphs[kept] = count;
        SyllableMachine.Find<SyllableMachines.Use>(buffer, categories.AsSpan(0, kept), glyphs.AsSpan(0, kept + 1));
    }

    // Whether the first glyph after this one that isn't an ignorable is a mark.
    private static bool IsMarkNext(GlyphInfo[] info, int index, int count, byte ignorable)
    {
        for (int i = index + 1; i < count; i++)
        {
            if (info[i].ShaperCategory != ignorable)
            {
                return info[i].IsUnicodeMark;
            }
        }

        return false;
    }

    /// <summary>_hb_clear_substitution_flags: a pause that forgets which glyphs were substituted.</summary>
    public static bool ClearSubstitutionFlags(ShapePlan plan, ShapingFont font, ShapingBuffer buffer)
    {
        GlyphInfo[] info = buffer.Info;
        for (int i = 0; i < buffer.Length; i++)
        {
            info[i].GlyphProps &= unchecked((ushort)~GlyphProperties.Substituted);
        }

        return false;
    }

    /// <summary>
    /// hb_syllabic_insert_dotted_circles: a dotted circle at the start of each broken syllable, after its repha
    /// where the shaper has one; false where nothing was inserted.
    /// </summary>
    public static bool InsertDottedCircles(ShapingFont font, ShapingBuffer buffer, int brokenType,
        byte dottedCircleCategory, int rephaCategory = -1, int dottedCirclePosition = -1)
    {
        if ((buffer.Scratch & ScratchFlags.HasBrokenSyllable) == 0)
        {
            return false;
        }

        if (!font.TryGetNominalGlyph(font.Face.FileSpan, DottedCircle, out uint glyph))
        {
            return false;
        }

        var dottedCircle = default(GlyphInfo);
        dottedCircle.ShaperCategory = dottedCircleCategory;
        if (dottedCirclePosition != -1)
        {
            dottedCircle.ShaperAuxiliary = (byte)dottedCirclePosition;
        }

        dottedCircle.Codepoint = glyph;
        buffer.ClearOutput();
        buffer.Index = 0;
        int lastSyllable = 0;
        while (buffer.Index < buffer.Length && buffer.Successful)
        {
            GlyphInfo current = buffer.Info[buffer.Index];
            int syllable = current.Syllable;
            if (lastSyllable != syllable && (syllable & 0x0F) == brokenType)
            {
                lastSyllable = syllable;
                GlyphInfo inserted = dottedCircle;
                inserted.Cluster = current.Cluster;
                inserted.Mask = current.Mask;
                inserted.Syllable = current.Syllable;
                if (rephaCategory != -1)
                {
                    while (buffer.Index < buffer.Length && buffer.Successful &&
                        lastSyllable == buffer.Info[buffer.Index].Syllable &&
                        buffer.Info[buffer.Index].ShaperCategory == rephaCategory)
                    {
                        buffer.NextGlyph();
                    }
                }

                buffer.OutputInfo(inserted);
            }
            else
            {
                buffer.NextGlyph();
            }
        }

        buffer.Sync();
        return true;
    }

    /// <summary>hb_syllabic_clear_var: a pause after which the syllables are no longer needed.</summary>
    public static bool ClearSyllables(ShapePlan plan, ShapingFont font, ShapingBuffer buffer) => false;

    /// <summary>
    /// _hb_preprocess_text_vowel_constraints: a dotted circle before the last character of each sequence the USE
    /// script development spec lists as invalid, for the buffer's script.
    /// </summary>
    public static void InsertVowelConstraintCircles(ShapingBuffer buffer)
    {
        int first = FirstConstraint(buffer.Script);
        if (first < 0)
        {
            return;
        }

        int end = first;
        while (end < VowelConstraints.Length && VowelConstraints[end].Script == VowelConstraints[first].Script)
        {
            end++;
        }

        var starts = new SequenceStarts(VowelConstraints[first].First, VowelConstraints[end - 1].First);
        for (int i = first; i < end; i++)
        {
            starts.Add(VowelConstraints[i].First);
        }

        buffer.ClearOutput();
        int count = buffer.Length;
        buffer.Index = 0;
        while (buffer.Index + 1 < count && buffer.Successful)
        {
            // The characters before the next that may start a sequence are copied on in one step.
            int candidate = buffer.Index;
            while (candidate + 1 < count && !starts.MayStart(buffer.Info[candidate].Codepoint))
            {
                candidate++;
            }

            if (candidate > buffer.Index)
            {
                buffer.NextGlyphs(candidate - buffer.Index);
                continue;
            }

            int length = MatchedLength(buffer, first, end, count);
            if (length == 3)
            {
                buffer.NextGlyph();
            }

            buffer.NextGlyph();
            if (length > 0)
            {
                buffer.OutputGlyph(DottedCircle);
                buffer.Previous.UnicodeProps &= unchecked((ushort)~UnicodeProperties.Continuation);
                buffer.NextGlyph();
            }
        }

        buffer.Sync();
    }

    private static int FirstConstraint(uint script)
    {
        ReadOnlySpan<VowelConstraint> constraints = VowelConstraints;
        for (int i = 0; i < constraints.Length; i++)
        {
            if (constraints[i].Script == script)
            {
                return i;
            }
        }

        return -1;
    }

    // The length of the invalid sequence at the buffer's index, 0 for none; a two-character one before the
    // longer one it starts, as HarfBuzz's generated switch tests them. The script's sequences, from first to end,
    // are in code point order, so those that start with the current character are found by halving.
    private static int MatchedLength(ShapingBuffer buffer, int first, int end, int count)
    {
        ReadOnlySpan<VowelConstraint> constraints = VowelConstraints;
        GlyphInfo[] info = buffer.Info;
        int index = buffer.Index;
        uint current = info[index].Codepoint;
        uint next = info[index + 1].Codepoint;
        int low = first;
        int high = end;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (constraints[middle].First < current)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        for (int i = low; i < end && constraints[i].First == current; i++)
        {
            VowelConstraint constraint = constraints[i];
            if (constraint.Second != next)
            {
                continue;
            }

            if (constraint.Third == 0)
            {
                return 2;
            }

            if (index + 2 < count && info[index + 2].Codepoint == constraint.Third)
            {
                return 3;
            }
        }

        return 0;
    }

    // The characters a script's sequences start with, as bits from the first of them; one past 128 of the first
    // is taken as a possible start, so the test only ever rules a character out.
    private struct SequenceStarts(uint first, uint last)
    {
        private const int Bits = 128;

        private ulong _low;
        private ulong _high;

        public void Add(uint character)
        {
            uint offset = character - first;
            if (offset < Bits / 2)
            {
                _low |= 1UL << (int)offset;
            }
            else if (offset < Bits)
            {
                _high |= 1UL << (int)(offset - (Bits / 2));
            }
        }

        public readonly bool MayStart(uint character)
        {
            uint offset = character - first;
            if (offset < Bits / 2)
            {
                return (_low & (1UL << (int)offset)) != 0;
            }

            if (offset < Bits)
            {
                return (_high & (1UL << (int)(offset - (Bits / 2)))) != 0;
            }

            return offset <= last - first;
        }
    }

    private readonly record struct VowelConstraint(uint Script, uint First, uint Second, uint Third);

    // HarfBuzz's ms-use/IndicShapingInvalidCluster.txt, each sequence with the script of its first character, in
    // code point order; a sequence a shorter one starts is left out, as gen-vowel-constraints.py leaves it.
    private static readonly VowelConstraint[] VowelConstraints =
    [
        new(0x44657661, 0x0905, 0x093A, 0), new(0x44657661, 0x0905, 0x093B, 0),
        new(0x44657661, 0x0905, 0x093E, 0), new(0x44657661, 0x0905, 0x0945, 0),
        new(0x44657661, 0x0905, 0x0946, 0), new(0x44657661, 0x0905, 0x0949, 0),
        new(0x44657661, 0x0905, 0x094A, 0), new(0x44657661, 0x0905, 0x094B, 0),
        new(0x44657661, 0x0905, 0x094C, 0), new(0x44657661, 0x0905, 0x094F, 0),
        new(0x44657661, 0x0905, 0x0956, 0), new(0x44657661, 0x0905, 0x0957, 0),
        new(0x44657661, 0x0906, 0x093A, 0), new(0x44657661, 0x0906, 0x0945, 0),
        new(0x44657661, 0x0906, 0x0946, 0), new(0x44657661, 0x0906, 0x0947, 0),
        new(0x44657661, 0x0906, 0x0948, 0), new(0x44657661, 0x0909, 0x0941, 0),
        new(0x44657661, 0x090F, 0x0945, 0), new(0x44657661, 0x090F, 0x0946, 0),
        new(0x44657661, 0x090F, 0x0947, 0), new(0x44657661, 0x0930, 0x094D, 0x0907),
        new(0x42656E67, 0x0985, 0x09BE, 0), new(0x42656E67, 0x098B, 0x09C3, 0),
        new(0x42656E67, 0x098C, 0x09E2, 0), new(0x47757275, 0x0A05, 0x0A3E, 0),
        new(0x47757275, 0x0A05, 0x0A48, 0), new(0x47757275, 0x0A05, 0x0A4C, 0),
        new(0x47757275, 0x0A72, 0x0A3F, 0), new(0x47757275, 0x0A72, 0x0A40, 0),
        new(0x47757275, 0x0A72, 0x0A47, 0), new(0x47757275, 0x0A73, 0x0A41, 0),
        new(0x47757275, 0x0A73, 0x0A42, 0), new(0x47757275, 0x0A73, 0x0A4B, 0),
        new(0x47756A72, 0x0A85, 0x0ABE, 0), new(0x47756A72, 0x0A85, 0x0AC5, 0),
        new(0x47756A72, 0x0A85, 0x0AC7, 0), new(0x47756A72, 0x0A85, 0x0AC8, 0),
        new(0x47756A72, 0x0A85, 0x0AC9, 0), new(0x47756A72, 0x0A85, 0x0ACB, 0),
        new(0x47756A72, 0x0A85, 0x0ACC, 0), new(0x47756A72, 0x0AC5, 0x0ABE, 0),
        new(0x4F727961, 0x0B05, 0x0B3E, 0), new(0x4F727961, 0x0B0F, 0x0B57, 0),
        new(0x4F727961, 0x0B13, 0x0B57, 0), new(0x54616D6C, 0x0B85, 0x0BC2, 0),
        new(0x54656C75, 0x0C12, 0x0C4C, 0), new(0x54656C75, 0x0C12, 0x0C55, 0),
        new(0x54656C75, 0x0C3F, 0x0C55, 0), new(0x54656C75, 0x0C46, 0x0C55, 0),
        new(0x54656C75, 0x0C4A, 0x0C55, 0), new(0x4B6E6461, 0x0C89, 0x0CBE, 0),
        new(0x4B6E6461, 0x0C8B, 0x0CBE, 0), new(0x4B6E6461, 0x0C92, 0x0CCC, 0),
        new(0x4D6C796D, 0x0D07, 0x0D57, 0), new(0x4D6C796D, 0x0D09, 0x0D57, 0),
        new(0x4D6C796D, 0x0D0E, 0x0D46, 0), new(0x4D6C796D, 0x0D12, 0x0D3E, 0),
        new(0x4D6C796D, 0x0D12, 0x0D57, 0), new(0x53696E68, 0x0D85, 0x0DCF, 0),
        new(0x53696E68, 0x0D85, 0x0DD0, 0), new(0x53696E68, 0x0D85, 0x0DD1, 0),
        new(0x53696E68, 0x0D8B, 0x0DDF, 0), new(0x53696E68, 0x0D8D, 0x0DD8, 0),
        new(0x53696E68, 0x0D8F, 0x0DDF, 0), new(0x53696E68, 0x0D91, 0x0DCA, 0),
        new(0x53696E68, 0x0D91, 0x0DD9, 0), new(0x53696E68, 0x0D91, 0x0DDA, 0),
        new(0x53696E68, 0x0D91, 0x0DDC, 0), new(0x53696E68, 0x0D91, 0x0DDD, 0),
        new(0x53696E68, 0x0D91, 0x0DDE, 0), new(0x53696E68, 0x0D94, 0x0DDF, 0),
        new(0x42726168, 0x11005, 0x11038, 0), new(0x42726168, 0x1100B, 0x1103E, 0),
        new(0x42726168, 0x1100F, 0x11042, 0), new(0x4B686F6A, 0x11200, 0x1122C, 0),
        new(0x4B686F6A, 0x11200, 0x11231, 0), new(0x4B686F6A, 0x11200, 0x11233, 0),
        new(0x4B686F6A, 0x11206, 0x1122C, 0), new(0x4B686F6A, 0x1122C, 0x11230, 0),
        new(0x4B686F6A, 0x1122C, 0x11231, 0), new(0x4B686F6A, 0x11240, 0x1122E, 0),
        new(0x53696E64, 0x112B0, 0x112E0, 0), new(0x53696E64, 0x112B0, 0x112E5, 0),
        new(0x53696E64, 0x112B0, 0x112E6, 0), new(0x53696E64, 0x112B0, 0x112E7, 0),
        new(0x53696E64, 0x112B0, 0x112E8, 0), new(0x54697268, 0x11481, 0x114B0, 0),
        new(0x54697268, 0x1148B, 0x114BA, 0), new(0x54697268, 0x1148D, 0x114BA, 0),
        new(0x54697268, 0x114AA, 0x114B5, 0), new(0x54697268, 0x114AA, 0x114B6, 0),
        new(0x4D6F6469, 0x11600, 0x11639, 0), new(0x4D6F6469, 0x11600, 0x1163A, 0),
        new(0x4D6F6469, 0x11601, 0x11639, 0), new(0x4D6F6469, 0x11601, 0x1163A, 0),
        new(0x54616B72, 0x11680, 0x116AD, 0), new(0x54616B72, 0x11680, 0x116B4, 0),
        new(0x54616B72, 0x11680, 0x116B5, 0), new(0x54616B72, 0x11686, 0x116B2, 0),
    ];
}
