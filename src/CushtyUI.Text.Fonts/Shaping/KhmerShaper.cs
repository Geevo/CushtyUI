using CushtyUI.Text.Unicode;

namespace CushtyUI.Text.Fonts;

/// <summary>
/// The shaper of Khmer: each syllable's Coeng Ro and pre-base vowel moved to its start, and the features applied
/// one syllable at a time (Follows HarfBuzz 14.1.0's src/hb-ot-shaper-khmer.cc, Old MIT License).
/// </summary>
internal sealed class KhmerShaper : ComplexShaper
{
    public static readonly KhmerShaper Instance = new();

    // khmer_category_t, as the syllable machine numbers them.
    private const int Halant = 4;
    private const int DottedCircle = 11;
    private const int Ra = 15;
    private const int VowelPreBase = 22;

    private const int ConsonantSyllable = 0;
    private const int BrokenCluster = 1;

    private const int Pref = 0;
    private const int Blwf = 1;
    private const int Abvf = 2;
    private const int Pstf = 3;
    private const int Cfar = 4;
    private const int BasicFeatureCount = 5;

    private KhmerShaper()
    {
    }

    // khmer_features: the basic features applied per syllable, then the others over the whole run.
    private static readonly (uint Tag, int Flags)[] Features =
    [
        (0x70726566, FeatureFlags.ManualJoiners | FeatureFlags.PerSyllable),
        (0x626C7766, FeatureFlags.ManualJoiners | FeatureFlags.PerSyllable),
        (0x61627666, FeatureFlags.ManualJoiners | FeatureFlags.PerSyllable),
        (0x70737466, FeatureFlags.ManualJoiners | FeatureFlags.PerSyllable),
        (0x63666172, FeatureFlags.ManualJoiners | FeatureFlags.PerSyllable),
        (0x70726573, FeatureFlags.GlobalManualJoiners),
        (0x61627673, FeatureFlags.GlobalManualJoiners),
        (0x626C7773, FeatureFlags.GlobalManualJoiners),
        (0x70737473, FeatureFlags.GlobalManualJoiners),
    ];

    public override bool CollectsFeatures => true;

    public override NormalizationMode Normalization => NormalizationMode.ComposedDiacriticsNoShortCircuit;

    public override ZeroWidthMarks ZeroWidthMarks => ZeroWidthMarks.None;

    public override bool FallbackPosition => false;

    public override ShaperKind Kind => ShaperKind.Khmer;

    public override void CollectFeatures(ShapePlan.PlanBuilder builder)
    {
        builder.AddGsubPause(SetupSyllables);
        builder.AddGsubPause(Reorder);
        builder.EnableFeature(0x6C6F636C, FeatureFlags.PerSyllable);
        builder.EnableFeature(0x63636D70, FeatureFlags.PerSyllable);
        for (int i = 0; i < BasicFeatureCount; i++)
        {
            builder.AddFeature(Features[i].Tag, Features[i].Flags);
        }

        builder.AddGsubPause(Syllables.ClearSyllables);
        for (int i = BasicFeatureCount; i < Features.Length; i++)
        {
            builder.AddFeature(Features[i].Tag, Features[i].Flags);
        }
    }

    public override void OverrideFeatures(ShapePlan.PlanBuilder builder)
    {
        builder.EnableFeature(0x636C6967);
        builder.DisableFeature(0x6C696761);
    }

    public override object? CreateData(ShapePlan plan, ShapingFont font)
    {
        var masks = new uint[Features.Length];
        for (int i = 0; i < masks.Length; i++)
        {
            masks[i] = (Features[i].Flags & FeatureFlags.Global) != 0 ? 0 : plan.Get1Mask(Features[i].Tag);
        }

        return masks;
    }

    // decompose_khmer: the split vowels decompose to the pre-base vowel and themselves.
    public override bool Decompose(ShapePlan plan, ShapingFont font, uint composite, out uint first, out uint second)
    {
        if (composite is 0x17BE or 0x17BF or 0x17C0 or 0x17C4 or 0x17C5)
        {
            first = 0x17C1;
            second = composite;
            return true;
        }

        return UnicodeCharacter.TryDecompose(composite, out first, out second);
    }

    public override bool Compose(ShapePlan plan, uint first, uint second, out uint composite)
    {
        if (GeneralCategories.IsMark(GeneralCategories.Of(first)))
        {
            composite = 0;
            return false;
        }

        return UnicodeCharacter.TryCompose(first, second, out composite);
    }

    public override void SetupMasks(ShapePlan plan, ShapingBuffer buffer, ShapingFont font)
    {
        GlyphInfo[] info = buffer.Info;
        for (int i = 0; i < buffer.Length; i++)
        {
            info[i].ShaperCategory = UnicodeCharacter.IndicCategory(info[i].Codepoint);
        }
    }

    private static bool SetupSyllables(ShapePlan plan, ShapingFont font, ShapingBuffer buffer)
    {
        Syllables.Find<SyllableMachines.Khmer>(buffer);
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
        var masks = (uint[])plan.ShaperData!;
        bool inserted = Syllables.InsertDottedCircles(font, buffer, BrokenCluster, DottedCircle);
        for (int start = 0; start < buffer.Length;)
        {
            int end = Syllables.NextSyllable(buffer, start);
            int type = buffer.Info[start].Syllable & 0x0F;
            if (type is ConsonantSyllable or BrokenCluster)
            {
                ReorderConsonantSyllable(masks, buffer, start, end);
            }

            start = end;
        }

        return inserted;
    }

    // reorder_consonant_syllable: below, above and post forms after the first glyph, a Coeng Ro and then a
    // pre-base vowel moved to the start.
    private static void ReorderConsonantSyllable(uint[] masks, ShapingBuffer buffer, int start, int end)
    {
        GlyphInfo[] info = buffer.Info;
        uint mask = masks[Blwf] | masks[Abvf] | masks[Pstf];
        for (int i = start + 1; i < end; i++)
        {
            info[i].Mask |= mask;
        }

        int coengs = 0;
        for (int i = start + 1; i < end; i++)
        {
            if (info[i].ShaperCategory == Halant && coengs <= 2 && i + 1 < end)
            {
                coengs++;
                if (info[i + 1].ShaperCategory != Ra)
                {
                    continue;
                }

                info[i].Mask |= masks[Pref];
                info[i + 1].Mask |= masks[Pref];
                buffer.MergeClusters(start, i + 2);
                GlyphInfo coeng = info[i];
                GlyphInfo ro = info[i + 1];
                Array.Copy(info, start, info, start + 2, i - start);
                info[start] = coeng;
                info[start + 1] = ro;
                if (masks[Cfar] != 0)
                {
                    for (int j = i + 2; j < end; j++)
                    {
                        info[j].Mask |= masks[Cfar];
                    }
                }

                coengs = 2;
            }
            else if (info[i].ShaperCategory == VowelPreBase)
            {
                buffer.MergeClusters(start, i + 1);
                GlyphInfo vowel = info[i];
                Array.Copy(info, start, info, start + 1, i - start);
                info[start] = vowel;
            }
        }
    }
}
