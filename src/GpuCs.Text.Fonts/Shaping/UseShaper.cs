using GpuCs.Text.Unicode;

namespace GpuCs.Text.Fonts;

/// <summary>
/// The Universal Shaping Engine, the shaper of the many Brahmic and other scripts without one of their own:
/// clusters found by the USE categories, the repha moved towards the end and pre-base vowels to the start, and
/// the joining forms of each cluster from its neighbours (Follows HarfBuzz 14.1.0's src/hb-ot-shaper-use.cc and
/// src/hb-ot-shaper-arabic-joining-list.hh, Old MIT License).
/// </summary>
internal sealed class UseShaper : ComplexShaper
{
    public static readonly UseShaper Instance = new();

    // The categories the shaper itself reads, numbered as the USE machine numbers them.
    private const int B = 1;
    private const int CGJ = 6;
    private const int H = 12;
    private const int Zwnj = 14;
    private const int R = 18;
    private const int VPre = 22;
    private const int VMPre = 23;
    private const int IS = 44;
    private const int HVM = 53;

    // use_syllable_type_t.
    private const int ViramaTerminatedCluster = 0;
    private const int SakotTerminatedCluster = 1;
    private const int StandardCluster = 2;
    private const int SymbolCluster = 5;
    private const int HieroglyphCluster = 6;
    private const int BrokenCluster = 7;
    private const int NonCluster = 8;

    private const int ReorderedClusters = (1 << ViramaTerminatedCluster) | (1 << SakotTerminatedCluster) |
        (1 << StandardCluster) | (1 << SymbolCluster) | (1 << BrokenCluster);

    // POST_BASE_FLAGS64: FAbv FBlw FPst FMAbv FMBlw FMPst MAbv MBlw MPst MPre VAbv VBlw VPst VPre VMAbv VMBlw
    // VMPst VMPre.
    private const ulong PostBaseFlags = (1UL << 24) | (1UL << 25) | (1UL << 26) | (1UL << 45) | (1UL << 46) |
        (1UL << 47) | (1UL << 27) | (1UL << 28) | (1UL << 29) | (1UL << 30) | (1UL << 33) | (1UL << 34) |
        (1UL << 35) | (1UL << 22) | (1UL << 37) | (1UL << 38) | (1UL << 39) | (1UL << 23);

    private const uint RphfTag = 0x72706866;

    private static readonly uint[] BasicFeatures =
        [0x726B7266, 0x61627666, 0x626C7766, 0x68616C66, 0x70737466, 0x76617475, 0x636A6374];

    // isol, init, medi, fina, the order of the joining forms below.
    private static readonly uint[] TopographicalFeatures = [0x69736F6C, 0x696E6974, 0x6D656469, 0x66696E61];

    private static readonly uint[] OtherFeatures = [0x61627673, 0x626C7773, 0x68616C6E, 0x70726573, 0x70737473];

    private const int FormIsolated = 0;
    private const int FormInitial = 1;
    private const int FormMedial = 2;
    private const int FormFinal = 3;
    private const int FormNone = 4;

    // has_arabic_joining: Adlam, Arabic, Chorasmian, Hanifi Rohingya, Mandaic, Manichaean, Mongolian, N'Ko, Old
    // Uyghur, Phags-pa, Psalter Pahlavi, Sogdian and Syriac.
    private static readonly uint[] JoiningScripts =
    [
        0x41646C6D, 0x41726162, 0x43687273, 0x526F6867, 0x4D616E64, 0x4D616E69, 0x4D6F6E67, 0x4E6B6F6F,
        0x4F756772, 0x50686167, 0x50686C70, 0x536F6764, 0x53797263,
    ];

    private UseShaper()
    {
    }

    public override bool CollectsFeatures => true;

    public override NormalizationMode Normalization => NormalizationMode.ComposedDiacriticsNoShortCircuit;

    public override ZeroWidthMarks ZeroWidthMarks => ZeroWidthMarks.ByGdefEarly;

    public override bool FallbackPosition => false;

    public override ShaperKind Kind => ShaperKind.UniversalShapingEngine;

    public override void CollectFeatures(ShapePlan.PlanBuilder builder)
    {
        builder.AddGsubPause(SetupSyllables);
        builder.EnableFeature(0x6C6F636C, FeatureFlags.PerSyllable);
        builder.EnableFeature(0x63636D70, FeatureFlags.PerSyllable);
        builder.EnableFeature(0x6E756B74, FeatureFlags.PerSyllable);
        builder.EnableFeature(0x616B686E, FeatureFlags.ManualZwj | FeatureFlags.PerSyllable);
        builder.AddGsubPause(Syllables.ClearSubstitutionFlags);
        builder.AddFeature(RphfTag, FeatureFlags.ManualZwj | FeatureFlags.PerSyllable);
        builder.AddGsubPause(RecordRepha);
        builder.AddGsubPause(Syllables.ClearSubstitutionFlags);
        builder.EnableFeature(0x70726566, FeatureFlags.ManualZwj | FeatureFlags.PerSyllable);
        builder.AddGsubPause(RecordPreBaseForm);
        foreach (uint tag in BasicFeatures)
        {
            builder.EnableFeature(tag, FeatureFlags.ManualZwj | FeatureFlags.PerSyllable);
        }

        builder.AddGsubPause(Reorder);
        builder.AddGsubPause(Syllables.ClearSyllables);
        foreach (uint tag in TopographicalFeatures)
        {
            builder.AddFeature(tag);
        }

        builder.AddGsubPause(null);
        foreach (uint tag in OtherFeatures)
        {
            builder.EnableFeature(tag, FeatureFlags.ManualZwj);
        }
    }

    public override object? CreateData(ShapePlan plan, ShapingFont font)
    {
        ArabicShaper.ArabicPlan? arabic = Array.IndexOf(JoiningScripts, plan.Script) >= 0
            ? ArabicShaper.CreatePlan(plan)
            : null;
        var forms = new uint[TopographicalFeatures.Length];
        uint allForms = 0;
        for (int i = 0; i < forms.Length; i++)
        {
            forms[i] = plan.Get1Mask(TopographicalFeatures[i]);
            if (forms[i] == plan.GlobalMask)
            {
                forms[i] = 0;
            }

            allForms |= forms[i];
        }

        return new UsePlan(plan.Get1Mask(RphfTag), arabic, forms, allForms);
    }

    public override void PreprocessText(ShapePlan plan, ShapingBuffer buffer, ShapingFont font)
    {
        Syllables.InsertVowelConstraintCircles(buffer);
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
        var use = (UsePlan)plan.ShaperData!;
        if (use.Arabic != null)
        {
            ArabicShaper.SetupJoiningMasks(use.Arabic, plan.Script, buffer);
        }

        GlyphInfo[] info = buffer.Info;
        for (int i = 0; i < buffer.Length; i++)
        {
            info[i].ShaperCategory = UnicodeCharacter.UseCategory(info[i].Codepoint);
        }
    }

    private static bool SetupSyllables(ShapePlan plan, ShapingFont font, ShapingBuffer buffer)
    {
        var use = (UsePlan)plan.ShaperData!;
        Syllables.FindUse(SyllableMachines.Use, buffer, CGJ, Zwnj);
        for (int start = 0; start < buffer.Length;)
        {
            int end = Syllables.NextSyllable(buffer, start);
            buffer.UnsafeToBreak(start, end);
            start = end;
        }

        SetupRephaMask(use, buffer);
        SetupTopographicalMasks(use, buffer);
        return false;
    }

    // setup_rphf_mask: a repha character, or the first three glyphs of each cluster, may form a repha.
    private static void SetupRephaMask(UsePlan use, ShapingBuffer buffer)
    {
        uint mask = use.RephaMask;
        if (mask == 0)
        {
            return;
        }

        GlyphInfo[] info = buffer.Info;
        for (int start = 0; start < buffer.Length;)
        {
            int end = Syllables.NextSyllable(buffer, start);
            int limit = info[start].ShaperCategory == R ? 1 : Math.Min(3, end - start);
            for (int i = start; i < start + limit; i++)
            {
                info[i].Mask |= mask;
            }

            start = end;
        }
    }

    // setup_topographical_masks: clusters that join take isolated, initial, medial and final forms as letters of
    // a joining script would, where the script has no joining types of its own.
    private static void SetupTopographicalMasks(UsePlan use, ShapingBuffer buffer)
    {
        if (use.Arabic != null || use.AllForms == 0)
        {
            return;
        }

        uint otherMasks = ~use.AllForms;
        int lastStart = 0;
        int lastForm = FormNone;
        GlyphInfo[] info = buffer.Info;
        for (int start = 0; start < buffer.Length;)
        {
            int end = Syllables.NextSyllable(buffer, start);
            int type = info[start].Syllable & 0x0F;
            if (type is HieroglyphCluster or NonCluster)
            {
                lastForm = FormNone;
            }
            else if (type <= BrokenCluster)
            {
                bool join = lastForm is FormFinal or FormIsolated;
                if (join)
                {
                    lastForm = lastForm == FormFinal ? FormMedial : FormInitial;
                    for (int i = lastStart; i < start; i++)
                    {
                        info[i].Mask = (info[i].Mask & otherMasks) | use.Forms[lastForm];
                    }
                }

                lastForm = join ? FormFinal : FormIsolated;
                for (int i = start; i < end; i++)
                {
                    info[i].Mask = (info[i].Mask & otherMasks) | use.Forms[lastForm];
                }
            }

            lastStart = start;
            start = end;
        }
    }

    // record_rphf_use: a glyph 'rphf' substituted is a repha from now on.
    private static bool RecordRepha(ShapePlan plan, ShapingFont font, ShapingBuffer buffer)
    {
        uint mask = ((UsePlan)plan.ShaperData!).RephaMask;
        if (mask == 0)
        {
            return false;
        }

        GlyphInfo[] info = buffer.Info;
        for (int start = 0; start < buffer.Length;)
        {
            int end = Syllables.NextSyllable(buffer, start);
            for (int i = start; i < end && (info[i].Mask & mask) != 0; i++)
            {
                if (info[i].Substituted)
                {
                    info[i].ShaperCategory = R;
                    break;
                }
            }

            start = end;
        }

        return false;
    }

    // record_pref_use: a glyph 'pref' substituted moves as a pre-base vowel does.
    private static bool RecordPreBaseForm(ShapePlan plan, ShapingFont font, ShapingBuffer buffer)
    {
        GlyphInfo[] info = buffer.Info;
        for (int start = 0; start < buffer.Length;)
        {
            int end = Syllables.NextSyllable(buffer, start);
            for (int i = start; i < end; i++)
            {
                if (info[i].Substituted)
                {
                    info[i].ShaperCategory = VPre;
                    break;
                }
            }

            start = end;
        }

        return false;
    }

    private static bool IsHalant(in GlyphInfo info)
    {
        return (info.ShaperCategory is H or HVM or IS) && !info.Ligated;
    }

    private static bool Reorder(ShapePlan plan, ShapingFont font, ShapingBuffer buffer)
    {
        bool inserted = Syllables.InsertDottedCircles(font, buffer, BrokenCluster, B, R);
        for (int start = 0; start < buffer.Length;)
        {
            int end = Syllables.NextSyllable(buffer, start);
            ReorderSyllable(buffer, start, end);
            start = end;
        }

        return inserted;
    }

    // reorder_syllable_use: the repha to before the first post-base glyph or the end, each pre-base vowel to the
    // start or after the last halant before it.
    private static void ReorderSyllable(ShapingBuffer buffer, int start, int end)
    {
        GlyphInfo[] info = buffer.Info;
        int type = info[start].Syllable & 0x0F;
        if ((IndicShaper.Flag(type) & ReorderedClusters) == 0)
        {
            return;
        }

        if (info[start].ShaperCategory == R && end - start > 1)
        {
            for (int i = start + 1; i < end; i++)
            {
                int category = info[i].ShaperCategory;
                bool postBase = (category < 64 && ((1UL << category) & PostBaseFlags) != 0) || IsHalant(info[i]);
                if (postBase || i == end - 1)
                {
                    int to = postBase ? i - 1 : i;
                    buffer.MergeClusters(start, to + 1);
                    GlyphInfo repha = info[start];
                    Array.Copy(info, start + 1, info, start, to - start);
                    info[to] = repha;
                    break;
                }
            }
        }

        int target = start;
        for (int i = start; i < end; i++)
        {
            int category = info[i].ShaperCategory;
            if (IsHalant(info[i]))
            {
                target = i + 1;
            }
            else if ((category is VPre or VMPre) && info[i].LigComp == 0 && target < i)
            {
                buffer.MergeClusters(target, i + 1);
                GlyphInfo vowel = info[i];
                Array.Copy(info, target, info, target + 1, i - target);
                info[target] = vowel;
            }
        }
    }

    /// <summary>What the USE keeps for a plan, use_shape_plan_t, with the joining form masks.</summary>
    private sealed record UsePlan(uint RephaMask, ArabicShaper.ArabicPlan? Arabic, uint[] Forms, uint AllForms);
}
