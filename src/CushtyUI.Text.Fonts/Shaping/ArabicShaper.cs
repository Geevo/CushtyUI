using CushtyUI.Text.Unicode;

namespace CushtyUI.Text.Fonts;

/// <summary>
/// The shaper of Arabic and Syriac: each letter's joining form picked from its neighbours, the forms' features
/// applied in the order the spec gives, stretching by 'stch' and the reordering of modifier combining marks
/// (Follows HarfBuzz 14.1.0's src/hb-ot-shaper-arabic.cc, Old MIT License). A font with no joining forms in GSUB
/// is shaped by <see cref="ArabicFallback"/>.
/// </summary>
internal sealed class ArabicShaper : ComplexShaper
{
    public static readonly ArabicShaper Instance = new();

    private const uint ArabicScript = 0x41726162;
    private const uint MongolianScript = 0x4D6F6E67;
    private const uint StretchTag = 0x73746368;

    // hb_arabic_joining_type_t: the state machine's columns, then T and X.
    private const int JoiningU = 0;
    private const int JoiningR = 2;
    private const int JoiningT = 6;
    private const int JoiningX = 7;

    // arabic_action_t: the forms in the order of FormFeatures, then none and the two stretching tiles.
    private const byte Isolated = 0;
    private const byte Final = 1;
    private const byte Final2 = 2;
    private const byte Final3 = 3;
    private const byte Medial = 4;
    private const byte Medial2 = 5;
    private const byte Initial = 6;
    private const byte NoAction = 7;
    private const byte StretchFixed = 8;
    private const byte StretchRepeating = 9;
    private const int FormCount = 7;

    private const uint HasStretch = ScratchFlags.Shaper0;
    private const int MaxStretchGlyphs = 256;
    private const int MaxCombiningMarks = 32;

    private ArabicShaper()
    {
    }

    /// <summary>isol, fina, fin2, fin3, medi, med2 and init: the features of the forms.</summary>
    private static ReadOnlySpan<uint> FormFeatures =>
        [0x69736F6C, 0x66696E61, 0x66696E32, 0x66696E33, 0x6D656469, 0x6D656432, 0x696E6974];

    // arabic_state_table: for each state and joining type, the previous letter's action, this one's and the state
    // that follows, packed as prev | curr << 8 | next << 16.
    private static readonly int[] States =
    [
        Entry(NoAction, NoAction, 0), Entry(NoAction, Isolated, 2), Entry(NoAction, Isolated, 1),
        Entry(NoAction, Isolated, 2), Entry(NoAction, Isolated, 1), Entry(NoAction, Isolated, 6),

        Entry(NoAction, NoAction, 0), Entry(NoAction, Isolated, 2), Entry(NoAction, Isolated, 1),
        Entry(NoAction, Isolated, 2), Entry(NoAction, Final2, 5), Entry(NoAction, Isolated, 6),

        Entry(NoAction, NoAction, 0), Entry(NoAction, Isolated, 2), Entry(Initial, Final, 1),
        Entry(Initial, Final, 3), Entry(Initial, Final, 4), Entry(Initial, Final, 6),

        Entry(NoAction, NoAction, 0), Entry(NoAction, Isolated, 2), Entry(Medial, Final, 1),
        Entry(Medial, Final, 3), Entry(Medial, Final, 4), Entry(Medial, Final, 6),

        Entry(NoAction, NoAction, 0), Entry(NoAction, Isolated, 2), Entry(Medial2, Isolated, 1),
        Entry(Medial2, Isolated, 2), Entry(Medial2, Final2, 5), Entry(Medial2, Isolated, 6),

        Entry(NoAction, NoAction, 0), Entry(NoAction, Isolated, 2), Entry(Isolated, Isolated, 1),
        Entry(Isolated, Isolated, 2), Entry(Isolated, Final2, 5), Entry(Isolated, Isolated, 6),

        Entry(NoAction, NoAction, 0), Entry(NoAction, Isolated, 2), Entry(NoAction, Isolated, 1),
        Entry(NoAction, Isolated, 2), Entry(NoAction, Final3, 5), Entry(NoAction, Isolated, 6),
    ];

    /// <summary>The modifier combining marks of UAX #53, which go before other marks of their class.</summary>
    private static ReadOnlySpan<uint> ModifierCombiningMarks =>
    [
        0x0654, 0x0655, 0x0658, 0x06DC, 0x06E3, 0x06E7, 0x06E8, 0x08CA, 0x08CB, 0x08CD, 0x08CE, 0x08CF, 0x08D3,
        0x08F3,
    ];

    public override bool CollectsFeatures => true;

    public override bool ReordersMarks => true;

    public override ShaperKind Kind => ShaperKind.Arabic;

    public override void CollectFeatures(ShapePlan.PlanBuilder builder)
    {
        builder.EnableFeature(StretchTag);
        builder.AddGsubPause(RecordStretch);
        builder.EnableFeature(0x63636D70, FeatureFlags.ManualZwj);
        builder.EnableFeature(0x6C6F636C, FeatureFlags.ManualZwj);
        builder.AddGsubPause(null);
        foreach (uint tag in FormFeatures)
        {
            bool hasFallback = builder.Script == ArabicScript && !IsSyriacFeature(tag);
            builder.AddFeature(tag, FeatureFlags.ManualZwj | (hasFallback ? FeatureFlags.HasFallback : 0));
            builder.AddGsubPause(null);
        }

        builder.AddGsubPause(null);
        builder.EnableFeature(0x726C6967, FeatureFlags.ManualZwj | FeatureFlags.HasFallback);
        if (builder.Script == ArabicScript)
        {
            builder.AddGsubPause(ArabicFallback.Shape);
        }

        builder.EnableFeature(0x63616C74, FeatureFlags.ManualZwj);
        if (!builder.HasFeature(0x72636C74))
        {
            builder.AddGsubPause(null);
        }

        builder.EnableFeature(0x6C696761, FeatureFlags.ManualZwj);
        builder.EnableFeature(0x636C6967, FeatureFlags.ManualZwj);
        builder.EnableFeature(0x6D736574, FeatureFlags.ManualZwj);
    }

    public override object? CreateData(ShapePlan plan, ShapingFont font)
    {
        ArabicPlan arabic = CreatePlan(plan);
        return arabic.DoFallback ? arabic with { Fallback = ArabicFallback.Create(plan, font) } : arabic;
    }

    /// <summary>data_create_arabic: the masks of the joining forms, for this shaper and the USE's.</summary>
    public static ArabicPlan CreatePlan(ShapePlan plan)
    {
        var masks = new uint[FormCount + 1];
        bool doFallback = plan.Script == ArabicScript;
        for (int i = 0; i < FormCount; i++)
        {
            uint tag = FormFeatures[i];
            masks[i] = plan.Get1Mask(tag);
            doFallback = doFallback && (IsSyriacFeature(tag) || plan.NeedsFallback(tag));
        }

        return new ArabicPlan(masks, doFallback, plan.Get1Mask(StretchTag) != 0);
    }

    public override void SetupMasks(ShapePlan plan, ShapingBuffer buffer, ShapingFont font)
    {
        SetupJoiningMasks((ArabicPlan)plan.ShaperData!, plan.Script, buffer);
    }

    /// <summary>setup_masks_arabic_plan: each glyph's joining form, as its mask.</summary>
    public static void SetupJoiningMasks(ArabicPlan arabic, uint script, ShapingBuffer buffer)
    {
        Join(buffer);
        if (script == MongolianScript)
        {
            CopyActionToVariationSelectors(buffer);
        }

        GlyphInfo[] info = buffer.Info;
        for (int i = 0; i < buffer.Length; i++)
        {
            info[i].Mask |= arabic.Masks[info[i].ShaperAuxiliary];
        }
    }

    public override void PostprocessGlyphs(ShapePlan plan, ShapingBuffer buffer, ShapingFont font)
    {
        ApplyStretch(buffer, font);
    }

    // reorder_marks_arabic: modifier combining marks of class 220 and then 230 go to the start of the run, given
    // classes below every Arabic one so the run stays in order.
    public override void ReorderMarks(ShapePlan plan, ShapingBuffer buffer, int start, int end)
    {
        GlyphInfo[] info = buffer.Info;
        Span<GlyphInfo> moved = stackalloc GlyphInfo[MaxCombiningMarks];
        int at = start;
        for (int combiningClass = 220; combiningClass <= 230; combiningClass += 10)
        {
            while (at < end && info[at].ModifiedCombiningClass < combiningClass)
            {
                at++;
            }

            if (at == end)
            {
                break;
            }

            if (info[at].ModifiedCombiningClass > combiningClass)
            {
                continue;
            }

            int runEnd = at;
            while (runEnd < end && info[runEnd].ModifiedCombiningClass == combiningClass &&
                ModifierCombiningMarks.Contains(info[runEnd].Codepoint))
            {
                runEnd++;
            }

            if (at == runEnd)
            {
                continue;
            }

            buffer.MergeClusters(start, runEnd);
            int count = Math.Min(runEnd - at, MaxCombiningMarks);
            info.AsSpan(at, count).CopyTo(moved);
            info.AsSpan(start, at - start).CopyTo(info.AsSpan(start + count));
            moved[..count].CopyTo(info.AsSpan(start));
            int newStart = start + runEnd - at;
            int newClass = combiningClass == 220 ? ModifiedCombiningClasses.Ccc22 : ModifiedCombiningClasses.Ccc26;
            while (start < newStart)
            {
                info[start].SetModifiedCombiningClass(newClass);
                start++;
            }

            at = runEnd;
        }
    }

    private static int Entry(byte previous, byte current, int next) => previous | (current << 8) | (next << 16);

    private static bool IsSyriacFeature(uint tag) => (tag & 0xFF) is '2' or '3';

    // get_joining_type: the listed type, or for an unlisted character T for a mark or format character, else U.
    private static int JoiningType(uint code, int category)
    {
        int type = UnicodeCharacter.JoiningType(code);
        if (type != JoiningX)
        {
            return type;
        }

        return category is GeneralCategories.NonSpacingMark or GeneralCategories.EnclosingMark
            or GeneralCategories.Format
            ? JoiningT
            : JoiningU;
    }

    // arabic_joining: walks the text through the state machine, the context either side included.
    private static void Join(ShapingBuffer buffer)
    {
        GlyphInfo[] info = buffer.Info;
        int count = buffer.Length;
        int previous = -1;
        int state = 0;
        for (int i = 0; i < buffer.PreContextLength; i++)
        {
            uint code = buffer.PreContext[i];
            int type = JoiningType(code, GeneralCategories.Of(code));
            if (type == JoiningT)
            {
                continue;
            }

            state = States[(state * 6) + type] >> 16;
            break;
        }

        for (int i = 0; i < count; i++)
        {
            int type = JoiningType(info[i].Codepoint, info[i].GeneralCategory);
            if (type == JoiningT)
            {
                info[i].ShaperAuxiliary = NoAction;
                continue;
            }

            int entry = States[(state * 6) + type];
            byte previousAction = (byte)entry;
            if (previousAction != NoAction && previous >= 0)
            {
                info[previous].ShaperAuxiliary = previousAction;
                buffer.UnsafeToBreak(previous, i + 1);
            }

            info[i].ShaperAuxiliary = (byte)(entry >> 8);
            previous = i;
            state = entry >> 16;
        }

        for (int i = 0; i < buffer.PostContextLength; i++)
        {
            uint code = buffer.PostContext[i];
            int type = JoiningType(code, GeneralCategories.Of(code));
            if (type == JoiningT)
            {
                continue;
            }

            int entry = States[(state * 6) + type];
            byte previousAction = (byte)entry;
            if (previousAction != NoAction && previous >= 0)
            {
                info[previous].ShaperAuxiliary = previousAction;
                buffer.UnsafeToBreak(previous, buffer.Length);
            }

            break;
        }
    }

    // mongolian_variation_selectors: a variation selector takes the action of the letter before it.
    private static void CopyActionToVariationSelectors(ShapingBuffer buffer)
    {
        GlyphInfo[] info = buffer.Info;
        for (int i = 1; i < buffer.Length; i++)
        {
            if (info[i].Codepoint is (>= 0x180B and <= 0x180D) or 0x180F)
            {
                info[i].ShaperAuxiliary = info[i - 1].ShaperAuxiliary;
            }
        }
    }

    // record_stch: after 'stch', what it multiplied is marked as fixed or repeating tiles by component.
    private static bool RecordStretch(ShapePlan plan, ShapingFont font, ShapingBuffer buffer)
    {
        if (!((ArabicPlan)plan.ShaperData!).HasStretch)
        {
            return false;
        }

        GlyphInfo[] info = buffer.Info;
        for (int i = 0; i < buffer.Length; i++)
        {
            if (info[i].Multiplied)
            {
                info[i].ShaperAuxiliary = info[i].LigComp % 2 != 0 ? StretchRepeating : StretchFixed;
                buffer.Scratch |= HasStretch;
            }
        }

        return false;
    }

    private static bool IsStretchTile(in GlyphInfo info) => info.ShaperAuxiliary is StretchFixed or StretchRepeating;

    // HB_ARABIC_GENERAL_CATEGORY_IS_WORD: the categories a stretched word is made of.
    private static bool IsWordCategory(int category)
    {
        return category is GeneralCategories.Unassigned or GeneralCategories.PrivateUse
            or GeneralCategories.ModifierLetter or GeneralCategories.OtherLetter or GeneralCategories.SpacingMark
            or GeneralCategories.EnclosingMark or GeneralCategories.NonSpacingMark or GeneralCategories.DecimalNumber
            or GeneralCategories.LetterNumber or GeneralCategories.OtherNumber or GeneralCategories.CurrencySymbol
            or GeneralCategories.ModifierSymbol or GeneralCategories.MathSymbol or GeneralCategories.OtherSymbol;
    }

    // apply_stch: each run of stretching tiles is filled out to the width of the rest of its word, the repeating
    // tiles repeated; one pass measures the glyphs it adds, a second writes them from the end.
    private static void ApplyStretch(ShapingBuffer buffer, ShapingFont font)
    {
        if ((buffer.Scratch & HasStretch) == 0)
        {
            return;
        }

        bool rightToLeft = buffer.Direction == ShapingDirection.RightToLeft;
        if (!rightToLeft)
        {
            buffer.Reverse();
        }

        ReadOnlySpan<byte> data = font.Face.FileSpan;
        int sign = font.XScale < 0 ? -1 : 1;
        int extraGlyphs = 0;
        for (int step = 0; step < 2; step++)
        {
            bool cut = step == 1;
            int count = buffer.Length;
            GlyphInfo[] info = buffer.Info;
            GlyphPosition[] positions = buffer.Pos;
            int newLength = count + extraGlyphs;
            int write = newLength;
            for (int i = count; i > 0; i--)
            {
                if (!IsStretchTile(info[i - 1]))
                {
                    if (cut)
                    {
                        write--;
                        info[write] = info[i - 1];
                        positions[write] = positions[i - 1];
                    }

                    continue;
                }

                int totalWidth = 0;
                int fixedWidth = 0;
                int repeatingWidth = 0;
                int fixedCount = 0;
                int repeatingCount = 0;
                int end = i;
                while (i > 0 && IsStretchTile(info[i - 1]))
                {
                    i--;
                    int width = font.HorizontalAdvance(data, info[i].Codepoint);
                    if (info[i].ShaperAuxiliary == StretchFixed)
                    {
                        fixedWidth += width;
                        fixedCount++;
                    }
                    else
                    {
                        repeatingWidth += width;
                        repeatingCount++;
                    }
                }

                int start = i;
                int context = i;
                while (context > 0 && !IsStretchTile(info[context - 1]) &&
                    (info[context - 1].IsDefaultIgnorable || IsWordCategory(info[context - 1].GeneralCategory)))
                {
                    context--;
                    totalWidth += positions[context].XAdvance;
                }

                i++;
                long remainingSigned = (long)totalWidth - fixedWidth;
                long repeatingSigned = repeatingWidth;
                if (sign < 0)
                {
                    remainingSigned = -remainingSigned;
                    repeatingSigned = -repeatingSigned;
                }

                int remaining = totalWidth - fixedWidth;
                long copies = 0;
                if (remainingSigned > repeatingSigned && repeatingSigned > 0)
                {
                    copies = (uint)((remainingSigned / repeatingSigned) - 1);
                }

                int overlap = 0;
                long shortfall = remainingSigned - (repeatingSigned * (copies + 1));
                if (shortfall > 0 && repeatingCount > 0)
                {
                    copies++;
                    long excess = ((copies + 1) * repeatingSigned) - remainingSigned;
                    if (excess > 0)
                    {
                        overlap = (int)(excess / (copies * repeatingCount));
                        remaining = 0;
                    }
                }

                long maxCopies = 0;
                if (repeatingCount > 0)
                {
                    int baseGlyphs = fixedCount + repeatingCount;
                    if (baseGlyphs < MaxStretchGlyphs)
                    {
                        maxCopies = (MaxStretchGlyphs - baseGlyphs) / repeatingCount;
                    }
                }

                copies = Math.Min(copies, maxCopies);
                if (!cut)
                {
                    long added = copies * repeatingCount;
                    if (extraGlyphs + added > int.MaxValue)
                    {
                        break;
                    }

                    extraGlyphs += (int)added;
                    continue;
                }

                buffer.UnsafeToBreak(context, end);
                int xOffset = remaining / 2;
                for (int index = end; index > start; index--)
                {
                    int width = font.HorizontalAdvance(data, info[index - 1].Codepoint);
                    long repeat = info[index - 1].ShaperAuxiliary == StretchRepeating ? 1 + copies : 1;
                    positions[index - 1].XAdvance = 0;
                    for (long copy = 0; copy < repeat; copy++)
                    {
                        if (rightToLeft)
                        {
                            xOffset -= width;
                            if (copy > 0)
                            {
                                xOffset += overlap;
                            }
                        }

                        positions[index - 1].XOffset = xOffset;
                        write--;
                        info[write] = info[index - 1];
                        positions[write] = positions[index - 1];
                        if (!rightToLeft)
                        {
                            xOffset += width;
                            if (copy > 0)
                            {
                                xOffset -= overlap;
                            }
                        }
                    }
                }
            }

            if (!cut)
            {
                if (!buffer.Ensure(count + extraGlyphs))
                {
                    break;
                }
            }
            else
            {
                buffer.Length = newLength;
            }
        }

        if (!rightToLeft)
        {
            buffer.Reverse();
        }
    }

    /// <summary>What the Arabic shaper keeps for a plan, arabic_shape_plan_t.</summary>
    internal sealed record ArabicPlan(uint[] Masks, bool DoFallback, bool HasStretch)
    {
        /// <summary>The lookups the fallback applies, made where the plan wants it and the font gives any.</summary>
        public ArabicFallbackPlan? Fallback { get; init; }
    }
}
