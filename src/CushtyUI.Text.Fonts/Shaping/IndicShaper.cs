using CushtyUI.Text.Unicode;

namespace CushtyUI.Text.Fonts;

/// <summary>
/// The shaper of the nine Indic scripts of Unicode's first blocks, Devanagari to Malayalam: each syllable's base
/// consonant found, its marks and pre-base forms put in visual order, reph and pre-base matras moved after the
/// basic features, and the features applied one syllable at a time (Follows HarfBuzz 14.1.0's
/// src/hb-ot-shaper-indic.cc and src/hb-ot-shaper-indic.hh, Old MIT License).
/// </summary>
internal sealed class IndicShaper : ComplexShaper
{
    public static readonly IndicShaper Instance = new();

    // indic_category_t, as the syllable machine numbers the categories.
    internal const int X = 0;
    internal const int Consonant = 1;
    internal const int Vowel = 2;
    internal const int Nukta = 3;
    internal const int Halant = 4;
    internal const int Zwnj = 5;
    internal const int Zwj = 6;
    internal const int Matra = 7;
    internal const int SM = 8;
    internal const int Placeholder = 10;
    internal const int DottedCircle = 11;
    internal const int RS = 12;
    internal const int MPst = 13;
    internal const int Repha = 14;
    internal const int Ra = 15;
    internal const int CM = 16;
    internal const int CS = 18;

    // ot_position_t: where in a syllable a character goes, left to right.
    internal const int PositionStart = 0;
    internal const int PositionRaToBecomeReph = 1;
    internal const int PositionPreM = 2;
    internal const int PositionPreC = 3;
    internal const int PositionBaseC = 4;
    internal const int PositionAfterMain = 5;
    internal const int PositionAboveC = 6;
    internal const int PositionBeforeSub = 7;
    internal const int PositionBelowC = 8;
    internal const int PositionAfterSub = 9;
    internal const int PositionBeforePost = 10;
    internal const int PositionPostC = 11;
    internal const int PositionAfterPost = 12;
    internal const int PositionSmvd = 13;
    internal const int PositionEnd = 14;

    private const int ConsonantSyllable = 0;
    private const int VowelSyllable = 1;
    private const int StandaloneCluster = 2;
    private const int BrokenCluster = 4;

    private const uint Devanagari = 0x44657661;
    private const uint Kannada = 0x4B6E6461;
    private const uint Malayalam = 0x4D6C796D;
    private const uint Tamil = 0x54616D6C;

    private const uint RphfTag = 0x72706866;
    private const uint PrefTag = 0x70726566;
    private const uint BlwfTag = 0x626C7766;
    private const uint PstfTag = 0x70737466;
    private const uint VatuTag = 0x76617475;

    // The features' places in Features, and the masks of the plan.
    private const int Rphf = 2;
    private const int Pref = 4;
    private const int Blwf = 5;
    private const int Abvf = 6;
    private const int Half = 7;
    private const int Pstf = 8;
    private const int Init = 11;
    private const int BasicFeatureCount = 11;

    private const int ConsonantFlags = (1 << Consonant) | (1 << CS) | (1 << Ra) | (1 << CM) | (1 << Vowel) |
        (1 << Placeholder) | (1 << DottedCircle);

    private const int JoinerFlags = (1 << Zwj) | (1 << Zwnj);
    private const int MatraFlags = (1 << Matra) | (1 << MPst);

    private IndicShaper()
    {
    }

    // indic_features: the basic features, applied one at a time after the initial reordering, then the others,
    // applied together after the final reordering.
    private static readonly (uint Tag, int Flags)[] Features =
    [
        (0x6E756B74, FeatureFlags.GlobalManualJoiners | FeatureFlags.PerSyllable),
        (0x616B686E, FeatureFlags.GlobalManualJoiners | FeatureFlags.PerSyllable),
        (RphfTag, FeatureFlags.ManualJoiners | FeatureFlags.PerSyllable),
        (0x726B7266, FeatureFlags.GlobalManualJoiners | FeatureFlags.PerSyllable),
        (PrefTag, FeatureFlags.ManualJoiners | FeatureFlags.PerSyllable),
        (BlwfTag, FeatureFlags.ManualJoiners | FeatureFlags.PerSyllable),
        (0x61627666, FeatureFlags.ManualJoiners | FeatureFlags.PerSyllable),
        (0x68616C66, FeatureFlags.ManualJoiners | FeatureFlags.PerSyllable),
        (PstfTag, FeatureFlags.ManualJoiners | FeatureFlags.PerSyllable),
        (VatuTag, FeatureFlags.GlobalManualJoiners | FeatureFlags.PerSyllable),
        (0x636A6374, FeatureFlags.GlobalManualJoiners | FeatureFlags.PerSyllable),
        (0x696E6974, FeatureFlags.ManualJoiners | FeatureFlags.PerSyllable),
        (0x70726573, FeatureFlags.GlobalManualJoiners | FeatureFlags.PerSyllable),
        (0x61627673, FeatureFlags.GlobalManualJoiners | FeatureFlags.PerSyllable),
        (0x626C7773, FeatureFlags.GlobalManualJoiners | FeatureFlags.PerSyllable),
        (0x70737473, FeatureFlags.GlobalManualJoiners | FeatureFlags.PerSyllable),
        (0x68616C6E, FeatureFlags.GlobalManualJoiners | FeatureFlags.PerSyllable),
    ];

    // indic_configs: the first is for a script not listed.
    private static readonly IndicConfig[] Configs =
    [
        new(0, false, 0, PositionBeforePost, RephMode.Implicit, BelowFormsMode.PreAndPost),
        new(Devanagari, true, 0x094D, PositionBeforePost, RephMode.Implicit, BelowFormsMode.PreAndPost),
        new(0x42656E67, true, 0x09CD, PositionAfterSub, RephMode.Implicit, BelowFormsMode.PreAndPost),
        new(0x47757275, true, 0x0A4D, PositionBeforeSub, RephMode.Implicit, BelowFormsMode.PreAndPost),
        new(0x47756A72, true, 0x0ACD, PositionBeforePost, RephMode.Implicit, BelowFormsMode.PreAndPost),
        new(0x4F727961, true, 0x0B4D, PositionAfterMain, RephMode.Implicit, BelowFormsMode.PreAndPost),
        new(Tamil, true, 0x0BCD, PositionAfterPost, RephMode.Implicit, BelowFormsMode.PreAndPost),
        new(0x54656C75, true, 0x0C4D, PositionAfterPost, RephMode.Explicit, BelowFormsMode.PostOnly),
        new(Kannada, true, 0x0CCD, PositionAfterPost, RephMode.Implicit, BelowFormsMode.PostOnly),
        new(Malayalam, true, 0x0D4D, PositionAfterMain, RephMode.LogicalRepha, BelowFormsMode.PreAndPost),
    ];

    public override bool CollectsFeatures => true;

    public override NormalizationMode Normalization => NormalizationMode.ComposedDiacriticsNoShortCircuit;

    public override ZeroWidthMarks ZeroWidthMarks => ZeroWidthMarks.None;

    public override bool FallbackPosition => false;

    public override ShaperKind Kind => ShaperKind.Indic;

    public override void CollectFeatures(ShapePlan.PlanBuilder builder)
    {
        builder.AddGsubPause(SetupSyllables);
        builder.EnableFeature(0x6C6F636C, FeatureFlags.PerSyllable);
        builder.EnableFeature(0x63636D70, FeatureFlags.PerSyllable);
        builder.AddGsubPause(InitialReordering);
        for (int i = 0; i < BasicFeatureCount; i++)
        {
            builder.AddFeature(Features[i].Tag, Features[i].Flags);
            builder.AddGsubPause(null);
        }

        builder.AddGsubPause(FinalReordering);
        for (int i = BasicFeatureCount; i < Features.Length; i++)
        {
            builder.AddFeature(Features[i].Tag, Features[i].Flags);
        }
    }

    public override void OverrideFeatures(ShapePlan.PlanBuilder builder)
    {
        builder.DisableFeature(0x6C696761);
        builder.AddGsubPause(Syllables.ClearSyllables);
    }

    public override object? CreateData(ShapePlan plan, ShapingFont font)
    {
        IndicConfig config = Configs[0];
        for (int i = 1; i < Configs.Length; i++)
        {
            if (plan.Script == Configs[i].Script)
            {
                config = Configs[i];
                break;
            }
        }

        bool oldSpec = config.HasOldSpec && (plan.ChosenScript[0] & 0xFF) != '2';
        bool zeroContext = !oldSpec && plan.Script != Malayalam;
        var masks = new uint[Features.Length];
        for (int i = 0; i < masks.Length; i++)
        {
            masks[i] = (Features[i].Flags & FeatureFlags.Global) != 0 ? 0 : plan.Get1Mask(Features[i].Tag);
        }

        return new IndicPlan(config, oldSpec, masks,
            new WouldSubstituteFeature(plan, RphfTag, zeroContext),
            new WouldSubstituteFeature(plan, PrefTag, zeroContext),
            new WouldSubstituteFeature(plan, BlwfTag, zeroContext),
            new WouldSubstituteFeature(plan, PstfTag, zeroContext),
            new WouldSubstituteFeature(plan, VatuTag, zeroContext));
    }

    public override void PreprocessText(ShapePlan plan, ShapingBuffer buffer, ShapingFont font)
    {
        Syllables.InsertVowelConstraintCircles(buffer);
    }

    public override bool Decompose(ShapePlan plan, ShapingFont font, uint composite, out uint first, out uint second)
    {
        // Devanagari RRA, Bengali RRA and RHA and Tamil AU stay whole.
        if (composite is 0x0931 or 0x09DC or 0x09DD or 0x0B94)
        {
            first = 0;
            second = 0;
            return false;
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

        if (first == 0x09AF && second == 0x09BC)
        {
            composite = 0x09DF;
            return true;
        }

        return UnicodeCharacter.TryCompose(first, second, out composite);
    }

    public override void SetupMasks(ShapePlan plan, ShapingBuffer buffer, ShapingFont font)
    {
        GlyphInfo[] info = buffer.Info;
        for (int i = 0; i < buffer.Length; i++)
        {
            uint code = info[i].Codepoint;
            info[i].ShaperCategory = UnicodeCharacter.IndicCategory(code);
            info[i].ShaperAuxiliary = UnicodeCharacter.IndicPosition(code);
        }
    }

    // is_one_of: a glyph that ligated is none of them.
    internal static bool IsOneOf(in GlyphInfo info, int flags)
    {
        return !info.Ligated && (Flag(info.ShaperCategory) & flags) != 0;
    }

    // FLAG_UNSAFE: categories past 31 have no flag.
    internal static int Flag(int value) => value < 32 ? 1 << value : 0;

    private static bool IsConsonant(in GlyphInfo info) => IsOneOf(info, ConsonantFlags);

    private static bool IsJoiner(in GlyphInfo info) => IsOneOf(info, JoinerFlags);

    private static bool IsHalant(in GlyphInfo info) => IsOneOf(info, 1 << Halant);

    private static bool SetupSyllables(ShapePlan plan, ShapingFont font, ShapingBuffer buffer)
    {
        Syllables.Find<SyllableMachines.Indic>(buffer);
        for (int start = 0; start < buffer.Length;)
        {
            int end = Syllables.NextSyllable(buffer, start);
            buffer.UnsafeToBreak(start, end);
            start = end;
        }

        return false;
    }

    private static bool InitialReordering(ShapePlan plan, ShapingFont font, ShapingBuffer buffer)
    {
        var indic = (IndicPlan)plan.ShaperData!;
        UpdateConsonantPositions(indic, font, buffer);
        bool inserted = Syllables.InsertDottedCircles(font, buffer, BrokenCluster, DottedCircle, Repha, PositionEnd);
        for (int start = 0; start < buffer.Length;)
        {
            int end = Syllables.NextSyllable(buffer, start);
            int type = buffer.Info[start].Syllable & 0x0F;
            if (type is ConsonantSyllable or VowelSyllable or StandaloneCluster or BrokenCluster)
            {
                ReorderConsonantSyllable(indic, font, buffer, start, end);
            }

            start = end;
        }

        return inserted;
    }

    // update_consonant_positions_indic: where each base consonant goes, by the forms the font gives it with a
    // virama.
    private static void UpdateConsonantPositions(IndicPlan indic, ShapingFont font, ShapingBuffer buffer)
    {
        uint virama = indic.LoadViramaGlyph(font);
        if (virama == 0)
        {
            return;
        }

        GlyphInfo[] info = buffer.Info;
        for (int i = 0; i < buffer.Length; i++)
        {
            if (info[i].ShaperAuxiliary == PositionBaseC)
            {
                info[i].ShaperAuxiliary = (byte)ConsonantPositionFromFace(indic, font, info[i].Codepoint, virama);
            }
        }
    }

    // consonant_position_from_face: virama then consonant, and consonant then virama for fonts made for the old
    // order.
    private static int ConsonantPositionFromFace(IndicPlan indic, ShapingFont font, uint consonant, uint virama)
    {
        ReadOnlySpan<uint> glyphs = [virama, consonant, virama];
        if (indic.Blwf.WouldSubstitute(font, glyphs[..2]) || indic.Blwf.WouldSubstitute(font, glyphs[1..]) ||
            indic.Vatu.WouldSubstitute(font, glyphs[..2]) || indic.Vatu.WouldSubstitute(font, glyphs[1..]))
        {
            return PositionBelowC;
        }

        if (indic.Pstf.WouldSubstitute(font, glyphs[..2]) || indic.Pstf.WouldSubstitute(font, glyphs[1..]))
        {
            return PositionPostC;
        }

        if (indic.Pref.WouldSubstitute(font, glyphs[..2]) || indic.Pref.WouldSubstitute(font, glyphs[1..]))
        {
            return PositionPostC;
        }

        return PositionBaseC;
    }

    // initial_reordering_consonant_syllable: vowel syllables, standalone and broken clusters are reordered as
    // consonant syllables are.
    private static void ReorderConsonantSyllable(IndicPlan indic, ShapingFont font, ShapingBuffer buffer, int start,
        int end)
    {
        GlyphInfo[] info = buffer.Info;

        // Kannada's Ra, halant, ZWJ behaves as Ra, ZWJ, halant.
        if (buffer.Script == Kannada && start + 3 <= end && IsOneOf(info[start], 1 << Ra) &&
            IsOneOf(info[start + 1], 1 << Halant) && IsOneOf(info[start + 2], 1 << Zwj))
        {
            buffer.MergeClusters(start + 1, start + 3);
            (info[start + 1], info[start + 2]) = (info[start + 2], info[start + 1]);
        }

        int baseConsonant = FindBase(indic, font, info, start, end, out bool hasReph);
        for (int i = start; i < baseConsonant; i++)
        {
            info[i].ShaperAuxiliary = (byte)Math.Min(PositionPreC, (int)info[i].ShaperAuxiliary);
        }

        if (baseConsonant < end)
        {
            info[baseConsonant].ShaperAuxiliary = PositionBaseC;
        }

        if (hasReph)
        {
            info[start].ShaperAuxiliary = PositionRaToBecomeReph;
        }

        if (indic.IsOldSpec)
        {
            MoveFirstPostBaseHalant(buffer, info, baseConsonant, end);
        }

        AttachMiscellaneousMarks(info, start, end);
        LetPostBaseConsonantsOwnMarks(info, baseConsonant, end);
        baseConsonant = SortSyllable(indic, buffer, info, start, end);
        SetSyllableMasks(indic, buffer, info, start, end, baseConsonant);
        SetPreBaseReorderingMasks(indic, font, info, end, baseConsonant);

        // A ZWNJ turns off the half forms of what comes before it, back to a consonant.
        for (int i = start + 1; i < end; i++)
        {
            if (!IsJoiner(info[i]))
            {
                continue;
            }

            bool nonJoiner = info[i].ShaperCategory == Zwnj;
            int before = i;
            do
            {
                before--;
                if (nonJoiner)
                {
                    info[before].Mask &= ~indic.Masks[Half];
                }
            }
            while (before > start && !IsConsonant(info[before]));
        }
    }

    // Step 1 of the initial reordering: the base consonant, the last that has no below- or post-base form, and
    // whether an initial Ra and halant make a reph.
    private static int FindBase(IndicPlan indic, ShapingFont font, GlyphInfo[] info, int start, int end,
        out bool hasReph)
    {
        IndicConfig config = indic.Config;
        int baseConsonant = end;
        hasReph = false;
        int limit = start;
        if (indic.Masks[Rphf] != 0 && start + 3 <= end &&
            ((config.RephMode == RephMode.Implicit && !IsJoiner(info[start + 2])) ||
             (config.RephMode == RephMode.Explicit && info[start + 2].ShaperCategory == Zwj)))
        {
            uint third = config.RephMode == RephMode.Explicit ? info[start + 2].Codepoint : 0;
            ReadOnlySpan<uint> glyphs = [info[start].Codepoint, info[start + 1].Codepoint, third];
            if (indic.Rphf.WouldSubstitute(font, glyphs[..2]) ||
                (config.RephMode == RephMode.Explicit && indic.Rphf.WouldSubstitute(font, glyphs)))
            {
                limit += 2;
                while (limit < end && IsJoiner(info[limit]))
                {
                    limit++;
                }

                baseConsonant = start;
                hasReph = true;
            }
        }
        else if (config.RephMode == RephMode.LogicalRepha && info[start].ShaperCategory == Repha)
        {
            limit += 1;
            while (limit < end && IsJoiner(info[limit]))
            {
                limit++;
            }

            baseConsonant = start;
            hasReph = true;
        }

        int at = end;
        bool seenBelow = false;
        do
        {
            at--;
            if (IsConsonant(info[at]))
            {
                int position = info[at].ShaperAuxiliary;
                if (position != PositionBelowC && (position != PositionPostC || seenBelow))
                {
                    baseConsonant = at;
                    break;
                }

                if (position == PositionBelowC)
                {
                    seenBelow = true;
                }

                baseConsonant = at;
            }
            else if (start < at && info[at].ShaperCategory == Zwj && info[at - 1].ShaperCategory == Halant)
            {
                // A ZWJ after a halant asks for a half form, and stops the search.
                break;
            }
        }
        while (at > limit);

        // With no other consonant, the Ra makes no reph and is the base.
        if (hasReph && baseConsonant == start && limit - baseConsonant <= 2)
        {
            hasReph = false;
        }

        return baseConsonant;
    }

    // Old-spec fonts: the first halant after the base goes after the last consonant, unless (in Kannada) a halant
    // ends the syllable already.
    private static void MoveFirstPostBaseHalant(ShapingBuffer buffer, GlyphInfo[] info, int baseConsonant, int end)
    {
        bool disallowDoubleHalants = buffer.Script == Kannada;
        for (int i = baseConsonant + 1; i < end; i++)
        {
            if (info[i].ShaperCategory != Halant)
            {
                continue;
            }

            int last;
            for (last = end - 1; last > i; last--)
            {
                if (IsConsonant(info[last]) || (disallowDoubleHalants && info[last].ShaperCategory == Halant))
                {
                    break;
                }
            }

            if (info[last].ShaperCategory != Halant && last > i)
            {
                GlyphInfo halant = info[i];
                Array.Copy(info, i + 1, info, i, last - i);
                info[last] = halant;
            }

            break;
        }
    }

    // Joiners, nuktas, register shifters, medial consonants and halants move with what comes before them.
    private static void AttachMiscellaneousMarks(GlyphInfo[] info, int start, int end)
    {
        const int Attached = JoinerFlags | (1 << Nukta) | (1 << RS) | (1 << CM) | (1 << Halant);
        int lastPosition = PositionStart;
        for (int i = start; i < end; i++)
        {
            if ((Flag(info[i].ShaperCategory) & Attached) != 0)
            {
                info[i].ShaperAuxiliary = (byte)lastPosition;
                if (info[i].ShaperCategory == Halant && info[i].ShaperAuxiliary == PositionPreM)
                {
                    // A halant doesn't move with a left matra.
                    for (int j = i; j > start; j--)
                    {
                        if (info[j - 1].ShaperAuxiliary != PositionPreM)
                        {
                            info[i].ShaperAuxiliary = info[j - 1].ShaperAuxiliary;
                            break;
                        }
                    }
                }
            }
            else if (info[i].ShaperAuxiliary != PositionSmvd)
            {
                if (info[i].ShaperCategory == MPst && i > start && info[i - 1].ShaperCategory == SM)
                {
                    info[i - 1].ShaperAuxiliary = info[i].ShaperAuxiliary;
                }

                lastPosition = info[i].ShaperAuxiliary;
            }
        }
    }

    // A post-base consonant owns what comes before it back to the last consonant or matra.
    private static void LetPostBaseConsonantsOwnMarks(GlyphInfo[] info, int baseConsonant, int end)
    {
        int last = baseConsonant;
        for (int i = baseConsonant + 1; i < end; i++)
        {
            if (IsConsonant(info[i]))
            {
                for (int j = last + 1; j < i; j++)
                {
                    if (info[j].ShaperAuxiliary < PositionSmvd)
                    {
                        info[j].ShaperAuxiliary = info[i].ShaperAuxiliary;
                    }
                }

                last = i;
            }
            else if ((Flag(info[i].ShaperCategory) & MatraFlags) != 0)
            {
                last = i;
            }
        }
    }

    // The syllable sorted by position, stable, its left matras back in their order, and the clusters of what
    // moved after the base merged; returns the base's new place.
    private static int SortSyllable(IndicPlan indic, ShapingBuffer buffer, GlyphInfo[] info, int start, int end)
    {
        // The syllable byte holds each glyph's place before the sort for now.
        byte syllable = info[start].Syllable;
        for (int i = start; i < end; i++)
        {
            info[i].Syllable = (byte)(i - start);
        }

        for (int i = start + 1; i < end; i++)
        {
            GlyphInfo moving = info[i];
            int slot = i;
            while (slot > start && info[slot - 1].ShaperAuxiliary > moving.ShaperAuxiliary)
            {
                info[slot] = info[slot - 1];
                slot--;
            }

            info[slot] = moving;
        }

        int firstLeftMatra = end;
        int lastLeftMatra = end;
        int baseConsonant = end;
        for (int i = start; i < end; i++)
        {
            if (info[i].ShaperAuxiliary == PositionBaseC)
            {
                baseConsonant = i;
                break;
            }

            if (info[i].ShaperAuxiliary == PositionPreM)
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
                if ((Flag(info[j].ShaperCategory) & MatraFlags) != 0)
                {
                    buffer.ReverseRange(runStart, j + 1);
                    runStart = j + 1;
                }
            }
        }

        if (indic.IsOldSpec || end - start > 127)
        {
            buffer.MergeClusters(baseConsonant, end);
        }
        else
        {
            for (int i = baseConsonant; i < end; i++)
            {
                if (info[i].Syllable == 255)
                {
                    continue;
                }

                int min = i;
                int max = i;
                int place = start + info[i].Syllable;
                while (place != i)
                {
                    min = Math.Min(min, place);
                    max = Math.Max(max, place);
                    int next = start + info[place].Syllable;
                    info[place].Syllable = 255;
                    place = next;
                }

                buffer.MergeClusters(Math.Max(baseConsonant, min), max + 1);
            }
        }

        for (int i = start; i < end; i++)
        {
            info[i].Syllable = syllable;
        }

        return baseConsonant;
    }

    // The masks of the basic features: reph, half and below forms before the base, below, above and post forms
    // after it.
    private static void SetSyllableMasks(IndicPlan indic, ShapingBuffer buffer, GlyphInfo[] info, int start, int end,
        int baseConsonant)
    {
        uint[] masks = indic.Masks;
        for (int i = start; i < end && info[i].ShaperAuxiliary == PositionRaToBecomeReph; i++)
        {
            info[i].Mask |= masks[Rphf];
        }

        uint mask = masks[Half];
        if (!indic.IsOldSpec && indic.Config.BelowFormsMode == BelowFormsMode.PreAndPost)
        {
            mask |= masks[Blwf];
        }

        for (int i = start; i < baseConsonant; i++)
        {
            info[i].Mask |= mask;
        }

        mask = masks[Blwf] | masks[Abvf] | masks[Pstf];
        for (int i = baseConsonant + 1; i < end; i++)
        {
            info[i].Mask |= mask;
        }

        // Old-spec Devanagari: a Ra and halant before the base, not followed by a ZWJ, take below forms.
        if (indic.IsOldSpec && buffer.Script == Devanagari)
        {
            for (int i = start; i + 1 < baseConsonant; i++)
            {
                if (info[i].ShaperCategory == Ra && info[i + 1].ShaperCategory == Halant &&
                    (i + 2 == baseConsonant || info[i + 2].ShaperCategory != Zwj))
                {
                    info[i].Mask |= masks[Blwf];
                    info[i + 1].Mask |= masks[Blwf];
                }
            }
        }
    }

    // The first pair after the base that 'pref' would substitute takes its mask.
    private static void SetPreBaseReorderingMasks(IndicPlan indic, ShapingFont font, GlyphInfo[] info, int end,
        int baseConsonant)
    {
        const int PrefLength = 2;
        if (indic.Masks[Pref] == 0 || baseConsonant + PrefLength >= end)
        {
            return;
        }

        Span<uint> glyphs = stackalloc uint[PrefLength];
        for (int i = baseConsonant + 1; i + PrefLength - 1 < end; i++)
        {
            glyphs[0] = info[i].Codepoint;
            glyphs[1] = info[i + 1].Codepoint;
            if (indic.Pref.WouldSubstitute(font, glyphs))
            {
                info[i].Mask |= indic.Masks[Pref];
                info[i + 1].Mask |= indic.Masks[Pref];
                break;
            }
        }
    }

    private static bool FinalReordering(ShapePlan plan, ShapingFont font, ShapingBuffer buffer)
    {
        if (buffer.Length == 0)
        {
            return false;
        }

        var indic = (IndicPlan)plan.ShaperData!;
        for (int start = 0; start < buffer.Length;)
        {
            int end = Syllables.NextSyllable(buffer, start);
            FinalReorderSyllable(indic, buffer, start, end);
            start = end;
        }

        return false;
    }

    // final_reordering_syllable_indic.
    private static void FinalReorderSyllable(IndicPlan indic, ShapingBuffer buffer, int start, int end)
    {
        GlyphInfo[] info = buffer.Info;

        // A virama the font split out of a ligature is a halant again.
        uint viramaGlyph = (uint)indic.ViramaGlyph;
        if (viramaGlyph != 0)
        {
            for (int i = start; i < end; i++)
            {
                if (info[i].Codepoint == viramaGlyph && info[i].Ligated && info[i].Multiplied)
                {
                    info[i].ShaperCategory = Halant;
                    info[i].GlyphProps &= unchecked((ushort)~(GlyphProperties.Ligated | GlyphProperties.Multiplied));
                }
            }
        }

        bool tryPref = indic.Masks[Pref] != 0;
        int baseConsonant = FinalBase(indic, buffer, info, start, end, ref tryPref);
        baseConsonant = MovePreBaseMatras(buffer, info, start, end, baseConsonant);
        baseConsonant = MoveReph(indic, buffer, info, start, end, baseConsonant);
        if (tryPref && baseConsonant + 1 < end)
        {
            MovePreBaseReorderingRa(indic, buffer, info, start, end, ref baseConsonant);
        }

        // An initial left matra takes 'init' where nothing that joins comes before it.
        if (info[start].ShaperAuxiliary == PositionPreM)
        {
            int before = start > 0 ? info[start - 1].GeneralCategory : -1;
            if (start == 0 || before < GeneralCategories.Format || before > GeneralCategories.NonSpacingMark)
            {
                info[start].Mask |= indic.Masks[Init];
            }
            else
            {
                buffer.UnsafeToBreak(start - 1, start + 1);
            }
        }
    }

    // The base found again after the basic features: the first glyph at or past the base position, moved by a
    // 'pref' that formed nothing and by Malayalam's below-base consonants, then back over nuktas and halants.
    private static int FinalBase(IndicPlan indic, ShapingBuffer buffer, GlyphInfo[] info, int start, int end,
        ref bool tryPref)
    {
        int baseConsonant;
        for (baseConsonant = start; baseConsonant < end; baseConsonant++)
        {
            if (info[baseConsonant].ShaperAuxiliary < PositionBaseC)
            {
                continue;
            }

            if (tryPref && baseConsonant + 1 < end)
            {
                for (int i = baseConsonant + 1; i < end; i++)
                {
                    if ((info[i].Mask & indic.Masks[Pref]) == 0)
                    {
                        continue;
                    }

                    if (!(info[i].Substituted && info[i].Ligated && !info[i].Multiplied))
                    {
                        baseConsonant = i;
                        while (baseConsonant < end && IsHalant(info[baseConsonant]))
                        {
                            baseConsonant++;
                        }

                        if (baseConsonant < end)
                        {
                            info[baseConsonant].ShaperAuxiliary = PositionBaseC;
                        }

                        tryPref = false;
                    }

                    break;
                }

                if (baseConsonant == end)
                {
                    break;
                }
            }

            if (buffer.Script == Malayalam)
            {
                for (int i = baseConsonant + 1; i < end; i++)
                {
                    while (i < end && IsJoiner(info[i]))
                    {
                        i++;
                    }

                    if (i == end || !IsHalant(info[i]))
                    {
                        break;
                    }

                    i++;
                    while (i < end && IsJoiner(info[i]))
                    {
                        i++;
                    }

                    if (i < end && IsConsonant(info[i]) && info[i].ShaperAuxiliary == PositionBelowC)
                    {
                        baseConsonant = i;
                        info[baseConsonant].ShaperAuxiliary = PositionBaseC;
                    }
                }
            }

            if (start < baseConsonant && info[baseConsonant].ShaperAuxiliary > PositionBaseC)
            {
                baseConsonant--;
            }

            break;
        }

        if (baseConsonant == end && start < baseConsonant && IsOneOf(info[baseConsonant - 1], 1 << Zwj))
        {
            baseConsonant--;
        }

        if (baseConsonant < end)
        {
            while (start < baseConsonant && IsOneOf(info[baseConsonant], (1 << Nukta) | (1 << Halant)))
            {
                baseConsonant--;
            }
        }

        return baseConsonant;
    }

    // Pre-base matras go after the last halant before the base that no ZWJ follows (but not in Malayalam and
    // Tamil), the clusters from them to the base merged.
    private static int MovePreBaseMatras(ShapingBuffer buffer, GlyphInfo[] info, int start, int end,
        int baseConsonant)
    {
        if (start + 1 >= end || start >= baseConsonant)
        {
            return baseConsonant;
        }

        int newPosition = baseConsonant == end ? baseConsonant - 2 : baseConsonant - 1;
        if (buffer.Script != Malayalam && buffer.Script != Tamil)
        {
            while (true)
            {
                while (newPosition > start && !IsOneOf(info[newPosition], MatraFlags | (1 << Halant)))
                {
                    newPosition--;
                }

                if (IsHalant(info[newPosition]) && info[newPosition].ShaperAuxiliary != PositionPreM)
                {
                    if (newPosition + 1 < end && info[newPosition + 1].ShaperCategory == Zwj && newPosition > start)
                    {
                        newPosition--;
                        continue;
                    }
                }
                else
                {
                    newPosition = start;
                }

                break;
            }
        }

        if (start < newPosition && info[newPosition].ShaperAuxiliary != PositionPreM)
        {
            for (int i = newPosition; i > start; i--)
            {
                if (info[i - 1].ShaperAuxiliary != PositionPreM)
                {
                    continue;
                }

                int oldPosition = i - 1;
                if (oldPosition < baseConsonant && baseConsonant <= newPosition)
                {
                    baseConsonant--;
                }

                GlyphInfo matra = info[oldPosition];
                Array.Copy(info, oldPosition + 1, info, oldPosition, newPosition - oldPosition);
                info[newPosition] = matra;
                buffer.MergeClusters(newPosition, Math.Min(end, baseConsonant + 1));
                newPosition--;
            }
        }
        else
        {
            for (int i = start; i < baseConsonant; i++)
            {
                if (info[i].ShaperAuxiliary == PositionPreM)
                {
                    buffer.MergeClusters(i, Math.Min(end, baseConsonant + 1));
                    break;
                }
            }
        }

        return baseConsonant;
    }

    // The reph goes where the script puts it: after a halant before the base, after the main consonant, after
    // the below forms, or before the trailing syllable modifiers.
    private static int MoveReph(IndicPlan indic, ShapingBuffer buffer, GlyphInfo[] info, int start, int end,
        int baseConsonant)
    {
        if (start + 1 >= end || info[start].ShaperAuxiliary != PositionRaToBecomeReph)
        {
            return baseConsonant;
        }

        bool isRepha = info[start].ShaperCategory == Repha;
        bool ligatedOnce = info[start].Ligated && !info[start].Multiplied;
        if (isRepha == ligatedOnce)
        {
            return baseConsonant;
        }

        int rephPosition = indic.Config.RephPosition;
        int newPosition = -1;
        if (rephPosition != PositionAfterPost)
        {
            newPosition = AfterHalantBeforeBase(info, start, baseConsonant);
            if (newPosition < 0 && rephPosition == PositionAfterMain)
            {
                newPosition = baseConsonant;
                while (newPosition + 1 < end && info[newPosition + 1].ShaperAuxiliary <= PositionAfterMain)
                {
                    newPosition++;
                }

                newPosition = newPosition < end ? newPosition : -1;
            }

            if (newPosition < 0 && rephPosition == PositionAfterSub)
            {
                const int Stops = (1 << PositionPostC) | (1 << PositionAfterPost) | (1 << PositionSmvd);
                newPosition = baseConsonant;
                while (newPosition + 1 < end && (Flag(info[newPosition + 1].ShaperAuxiliary) & Stops) == 0)
                {
                    newPosition++;
                }

                newPosition = newPosition < end ? newPosition : -1;
            }
        }

        if (newPosition < 0)
        {
            newPosition = AfterHalantBeforeBase(info, start, baseConsonant);
        }

        if (newPosition < 0)
        {
            newPosition = end - 1;
            while (newPosition > start && info[newPosition].ShaperAuxiliary == PositionSmvd)
            {
                newPosition--;
            }

            if (IsHalant(info[newPosition]))
            {
                for (int i = baseConsonant + 1; i < newPosition; i++)
                {
                    if ((Flag(info[i].ShaperCategory) & MatraFlags) != 0)
                    {
                        newPosition--;
                    }
                }
            }
        }

        buffer.MergeClusters(start, newPosition + 1);
        GlyphInfo reph = info[start];
        Array.Copy(info, start + 1, info, start, newPosition - start);
        info[newPosition] = reph;
        if (start < baseConsonant && baseConsonant <= newPosition)
        {
            baseConsonant--;
        }

        return baseConsonant;
    }

    // Reph steps 2 and 5: after the first halant before the base, and after a joiner that follows it; -1 where
    // there is none.
    private static int AfterHalantBeforeBase(GlyphInfo[] info, int start, int baseConsonant)
    {
        int position = start + 1;
        while (position < baseConsonant && !IsHalant(info[position]))
        {
            position++;
        }

        if (position < baseConsonant && IsHalant(info[position]))
        {
            if (position + 1 < baseConsonant && IsJoiner(info[position + 1]))
            {
                position++;
            }

            return position;
        }

        return -1;
    }

    // A Ra that 'pref' ligated moves before the base, after the last matra or halant before it.
    private static void MovePreBaseReorderingRa(IndicPlan indic, ShapingBuffer buffer, GlyphInfo[] info, int start,
        int end, ref int baseConsonant)
    {
        for (int i = baseConsonant + 1; i < end; i++)
        {
            if ((info[i].Mask & indic.Masks[Pref]) == 0)
            {
                continue;
            }

            if (info[i].Ligated && !info[i].Multiplied)
            {
                int newPosition = baseConsonant;
                if (buffer.Script != Malayalam && buffer.Script != Tamil)
                {
                    while (newPosition > start && !IsOneOf(info[newPosition - 1], MatraFlags | (1 << Halant)))
                    {
                        newPosition--;
                    }
                }

                if (newPosition > start && IsHalant(info[newPosition - 1]) && newPosition < end &&
                    IsJoiner(info[newPosition]))
                {
                    newPosition++;
                }

                int oldPosition = i;
                buffer.MergeClusters(newPosition, oldPosition + 1);
                GlyphInfo ra = info[oldPosition];
                Array.Copy(info, newPosition, info, newPosition + 1, oldPosition - newPosition);
                info[newPosition] = ra;
                if (newPosition <= baseConsonant && baseConsonant < oldPosition)
                {
                    baseConsonant++;
                }
            }

            break;
        }
    }

    private enum RephMode
    {
        Implicit,
        Explicit,
        LogicalRepha,
    }

    private enum BelowFormsMode
    {
        PreAndPost,
        PostOnly,
    }

    private sealed record IndicConfig(uint Script, bool HasOldSpec, uint Virama, int RephPosition, RephMode RephMode,
        BelowFormsMode BelowFormsMode);

    /// <summary>What the Indic shaper keeps for a plan, indic_shape_plan_t.</summary>
    private sealed class IndicPlan(IndicConfig config, bool isOldSpec, uint[] masks, WouldSubstituteFeature rphf,
        WouldSubstituteFeature pref, WouldSubstituteFeature blwf, WouldSubstituteFeature pstf,
        WouldSubstituteFeature vatu)
    {
        public IndicConfig Config { get; } = config;

        public bool IsOldSpec { get; } = isOldSpec;

        public uint[] Masks { get; } = masks;

        public WouldSubstituteFeature Rphf { get; } = rphf;

        public WouldSubstituteFeature Pref { get; } = pref;

        public WouldSubstituteFeature Blwf { get; } = blwf;

        public WouldSubstituteFeature Pstf { get; } = pstf;

        public WouldSubstituteFeature Vatu { get; } = vatu;

        /// <summary>The virama's glyph, -1 until the first shaping looks it up.</summary>
        public long ViramaGlyph { get; private set; } = -1;

        // load_virama_glyph: 0 where the script has no virama or the font no glyph for it.
        public uint LoadViramaGlyph(ShapingFont font)
        {
            if (ViramaGlyph < 0)
            {
                uint glyph = 0;
                if (Config.Virama != 0 && font.TryGetNominalGlyph(font.Face.FileSpan, Config.Virama, out uint found))
                {
                    glyph = found;
                }

                ViramaGlyph = glyph;
            }

            return (uint)ViramaGlyph;
        }
    }
}

/// <summary>
/// hb_indic_would_substitute_feature_t: the lookups of the stage a feature is in, asked whether they would
/// substitute a few glyphs standing alone.
/// </summary>
internal sealed class WouldSubstituteFeature
{
    private readonly int[] _lookups;
    private readonly bool _zeroContext;

    public WouldSubstituteFeature(ShapePlan plan, uint tag, bool zeroContext)
    {
        ReadOnlySpan<ShapePlan.LookupMap> lookups = plan.StageLookups(0, tag);
        _lookups = new int[lookups.Length];
        for (int i = 0; i < lookups.Length; i++)
        {
            _lookups[i] = lookups[i].Index;
        }

        _zeroContext = zeroContext;
    }

    public bool WouldSubstitute(ShapingFont font, ReadOnlySpan<uint> glyphs)
    {
        foreach (int lookup in _lookups)
        {
            if (SubstitutionLookups.WouldSubstitute(font, lookup, glyphs, _zeroContext))
            {
                return true;
            }
        }

        return false;
    }
}
