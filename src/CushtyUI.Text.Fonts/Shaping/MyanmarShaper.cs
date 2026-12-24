using CushtyUI.Text.Unicode;

namespace CushtyUI.Text.Fonts;

/// <summary>
/// The shaper of Myanmar: each syllable's kinzi, medial Ra and pre-base vowels put in visual order, and the
/// features applied one syllable at a time (Follows HarfBuzz 14.1.0's src/hb-ot-shaper-myanmar.cc, Old MIT
/// License).
/// </summary>
internal sealed class MyanmarShaper : ComplexShaper
{
    public static readonly MyanmarShaper Instance = new();

    // myanmar_category_t, as the syllable machine numbers them.
    private const int Consonant = 1;
    private const int IndependentVowel = 2;
    private const int Halant = 4;
    private const int A = 9;
    private const int GenericBase = 10;
    private const int DottedCircle = 11;
    private const int Ra = 15;
    private const int CS = 18;
    private const int VowelBelow = 21;
    private const int VowelPreBase = 22;
    private const int Asat = 32;
    private const int MedialRa = 36;
    private const int VariationSelector = 40;

    private const int ConsonantFlags = (1 << Consonant) | (1 << CS) | (1 << Ra) | (1 << IndependentVowel) |
        (1 << GenericBase) | (1 << DottedCircle);

    private const int ConsonantSyllable = 0;
    private const int BrokenCluster = 1;

    private static readonly uint[] BasicFeatures = [0x72706866, 0x70726566, 0x626C7766, 0x70737466];
    private static readonly uint[] OtherFeatures = [0x70726573, 0x61627673, 0x626C7773, 0x70737473];

    private MyanmarShaper()
    {
    }

    public override bool CollectsFeatures => true;

    public override NormalizationMode Normalization => NormalizationMode.ComposedDiacriticsNoShortCircuit;

    public override ZeroWidthMarks ZeroWidthMarks => ZeroWidthMarks.ByGdefEarly;

    public override bool FallbackPosition => false;

    public override ShaperKind Kind => ShaperKind.Myanmar;

    public override void CollectFeatures(ShapePlan.PlanBuilder builder)
    {
        builder.AddGsubPause(SetupSyllables);
        builder.EnableFeature(0x6C6F636C, FeatureFlags.PerSyllable);
        builder.EnableFeature(0x63636D70, FeatureFlags.PerSyllable);
        builder.AddGsubPause(Reorder);
        foreach (uint tag in BasicFeatures)
        {
            builder.EnableFeature(tag, FeatureFlags.ManualZwj | FeatureFlags.PerSyllable);
            builder.AddGsubPause(null);
        }

        builder.AddGsubPause(Syllables.ClearSyllables);
        foreach (uint tag in OtherFeatures)
        {
            builder.EnableFeature(tag, FeatureFlags.ManualZwj);
        }
    }

    public override void SetupMasks(ShapePlan plan, ShapingBuffer buffer, ShapingFont font)
    {
        GlyphInfo[] info = buffer.Info;
        for (int i = 0; i < buffer.Length; i++)
        {
            info[i].ShaperCategory = UnicodeCharacter.IndicCategory(info[i].Codepoint);
        }
    }

    private static bool IsConsonant(in GlyphInfo info)
    {
        return !info.Ligated && (IndicShaper.Flag(info.ShaperCategory) & ConsonantFlags) != 0;
    }

    private static bool SetupSyllables(ShapePlan plan, ShapingFont font, ShapingBuffer buffer)
    {
        Syllables.Find<SyllableMachines.Myanmar>(buffer);
        for (int start = 0; start < buffer.Length;)
        {
            int end = Syllables.NextSyllable(buffer, start);
            buffer.UnsafeToBreak(start, end);
            start = end;
        }

        return false;
    }

    private static bool Reorder(ShapePlan plan, ShapingFont font, ShapingBuffer buffer)
    {
        bool inserted = Syllables.InsertDottedCircles(font, buffer, BrokenCluster, DottedCircle);
        for (int start = 0; start < buffer.Length;)
        {
            int end = Syllables.NextSyllable(buffer, start);
            int type = buffer.Info[start].Syllable & 0x0F;
            if (type is ConsonantSyllable or BrokenCluster)
            {
                ReorderConsonantSyllable(buffer, start, end);
            }

            start = end;
        }

        return inserted;
    }

    // initial_reordering_consonant_syllable: positions from the base and the kinzi, a stable sort by them that
    // merges the clusters of what moves, and the left matras back in their order.
    private static void ReorderConsonantSyllable(ShapingBuffer buffer, int start, int end)
    {
        GlyphInfo[] info = buffer.Info;
        int baseConsonant = end;
        bool hasKinzi = false;
        int limit = start;
        if (start + 3 <= end && info[start].ShaperCategory == Ra && info[start + 1].ShaperCategory == Asat &&
            info[start + 2].ShaperCategory == Halant)
        {
            limit += 3;
            baseConsonant = start;
            hasKinzi = true;
        }

        if (!hasKinzi)
        {
            baseConsonant = limit;
        }

        for (int i = limit; i < end; i++)
        {
            if (IsConsonant(info[i]))
            {
                baseConsonant = i;
                break;
            }
        }

        SetPositions(info, start, end, baseConsonant, hasKinzi);
        SortByPosition(buffer, start, end);

        int firstLeftMatra = end;
        int lastLeftMatra = end;
        for (int i = start; i < end; i++)
        {
            if (info[i].ShaperAuxiliary == IndicShaper.PositionPreM)
            {
                if (firstLeftMatra == end)
                {
                    firstLeftMatra = i;
                }

                lastLeftMatra = i;
            }
        }

        if (firstLeftMatra < lastLeftMatra)
        {
            buffer.ReverseRange(firstLeftMatra, lastLeftMatra + 1);
            int runStart = firstLeftMatra;
            for (int j = runStart; j <= lastLeftMatra; j++)
            {
                if (info[j].ShaperCategory == VowelPreBase)
                {
                    buffer.ReverseRange(runStart, j + 1);
                    runStart = j + 1;
                }
            }
        }
    }

    // The kinzi after the main consonant, what comes before the base before it, medial Ra and left matras before
    // it, then below vowels, anusvara and the rest after it in the order the script writes them.
    private static void SetPositions(GlyphInfo[] info, int start, int end, int baseConsonant, bool hasKinzi)
    {
        int at = start;
        for (; at < start + (hasKinzi ? 3 : 0); at++)
        {
            info[at].ShaperAuxiliary = IndicShaper.PositionAfterMain;
        }

        for (; at < baseConsonant; at++)
        {
            info[at].ShaperAuxiliary = IndicShaper.PositionPreC;
        }

        if (at < end)
        {
            info[at].ShaperAuxiliary = IndicShaper.PositionBaseC;
            at++;
        }

        byte position = IndicShaper.PositionAfterMain;
        for (; at < end; at++)
        {
            int category = info[at].ShaperCategory;
            if (category == MedialRa)
            {
                info[at].ShaperAuxiliary = IndicShaper.PositionPreC;
            }
            else if (category == VowelPreBase)
            {
                info[at].ShaperAuxiliary = IndicShaper.PositionPreM;
            }
            else if (category == VariationSelector)
            {
                info[at].ShaperAuxiliary = info[at - 1].ShaperAuxiliary;
            }
            else if (position == IndicShaper.PositionAfterMain && category == VowelBelow)
            {
                position = IndicShaper.PositionBelowC;
                info[at].ShaperAuxiliary = position;
            }
            else if (position == IndicShaper.PositionBelowC && category == A)
            {
                info[at].ShaperAuxiliary = IndicShaper.PositionBeforeSub;
            }
            else if (position == IndicShaper.PositionBelowC && category == VowelBelow)
            {
                info[at].ShaperAuxiliary = position;
            }
            else if (position == IndicShaper.PositionBelowC)
            {
                position = IndicShaper.PositionAfterSub;
                info[at].ShaperAuxiliary = position;
            }
            else
            {
                info[at].ShaperAuxiliary = position;
            }
        }
    }

    // hb_buffer_t::sort by position: stable, each glyph that moves merging the clusters it moves across.
    private static void SortByPosition(ShapingBuffer buffer, int start, int end)
    {
        GlyphInfo[] info = buffer.Info;
        for (int i = start + 1; i < end; i++)
        {
            int target = i;
            while (target > start && info[target - 1].ShaperAuxiliary > info[i].ShaperAuxiliary)
            {
                target--;
            }

            if (i == target)
            {
                continue;
            }

            buffer.MergeClusters(target, i + 1);
            GlyphInfo moving = info[i];
            Array.Copy(info, target, info, target + 1, i - target);
            info[target] = moving;
        }
    }
}

/// <summary>
/// The shaper of Myanmar text in Zawgyi, the visual encoding: nothing reordered, normalized or zeroed (Follows
/// HarfBuzz 14.1.0's src/hb-ot-shaper-myanmar.cc, Old MIT License).
/// </summary>
internal sealed class MyanmarZawgyiShaper : ComplexShaper
{
    public static readonly MyanmarZawgyiShaper Instance = new();

    private MyanmarZawgyiShaper()
    {
    }

    public override NormalizationMode Normalization => NormalizationMode.None;

    public override ZeroWidthMarks ZeroWidthMarks => ZeroWidthMarks.None;

    public override bool FallbackPosition => false;

    public override ShaperKind Kind => ShaperKind.MyanmarZawgyi;
}
