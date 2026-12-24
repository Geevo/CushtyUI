namespace CushtyUI.Text.Fonts;

/// <summary>
/// The shaper of Hangul: jamo composed into syllables the font has, syllables it lacks decomposed into jamo that
/// take the ljmo, vjmo and tjmo features, and tone marks moved before their syllable (Follows HarfBuzz 14.1.0's
/// src/hb-ot-shaper-hangul.cc, Old MIT License).
/// </summary>
internal sealed class HangulShaper : ComplexShaper
{
    public static readonly HangulShaper Instance = new();

    // The jamo features, by the index each glyph keeps in its auxiliary byte: none, ljmo, vjmo, tjmo.
    private const byte LeadingJamo = 1;
    private const byte VowelJamo = 2;
    private const byte TrailingJamo = 3;

    private static readonly uint[] Features = [0, 0x6C6A6D6F, 0x766A6D6F, 0x746A6D6F];

    private const uint LBase = 0x1100;
    private const uint VBase = 0x1161;
    private const uint TBase = 0x11A7;
    private const uint LCount = 19;
    private const uint VCount = 21;
    private const uint TCount = 28;
    private const uint SBase = 0xAC00;
    private const uint NCount = VCount * TCount;
    private const uint SCount = LCount * NCount;
    private const uint DottedCircle = 0x25CC;

    private HangulShaper()
    {
    }

    public override bool CollectsFeatures => true;

    public override NormalizationMode Normalization => NormalizationMode.None;

    public override ZeroWidthMarks ZeroWidthMarks => ZeroWidthMarks.None;

    public override ShaperKind Kind => ShaperKind.Hangul;

    public override void CollectFeatures(ShapePlan.PlanBuilder builder)
    {
        for (int i = LeadingJamo; i < Features.Length; i++)
        {
            builder.AddFeature(Features[i]);
        }
    }

    public override void OverrideFeatures(ShapePlan.PlanBuilder builder)
    {
        builder.DisableFeature(0x63616C74);
    }

    public override object? CreateData(ShapePlan plan, ShapingFont font)
    {
        var masks = new uint[Features.Length];
        for (int i = LeadingJamo; i < masks.Length; i++)
        {
            masks[i] = plan.Get1Mask(Features[i]);
        }

        return masks;
    }

    public override void SetupMasks(ShapePlan plan, ShapingBuffer buffer, ShapingFont font)
    {
        var masks = (uint[])plan.ShaperData!;
        GlyphInfo[] info = buffer.Info;
        for (int i = 0; i < buffer.Length; i++)
        {
            info[i].Mask |= masks[info[i].ShaperAuxiliary];
        }
    }

    private static bool IsCombiningL(uint code) => code - LBase < LCount;

    private static bool IsCombiningV(uint code) => code - VBase < VCount;

    private static bool IsCombiningT(uint code) => code - (TBase + 1) < TCount - 1;

    private static bool IsCombinedS(uint code) => code - SBase < SCount;

    private static bool IsL(uint code) => code is (>= 0x1100 and <= 0x115F) or (>= 0xA960 and <= 0xA97C);

    private static bool IsV(uint code) => code is (>= 0x1160 and <= 0x11A7) or (>= 0xD7B0 and <= 0xD7C6);

    private static bool IsT(uint code) => code is (>= 0x11A8 and <= 0x11FF) or (>= 0xD7CB and <= 0xD7FB);

    private static bool IsTone(uint code) => code is 0x302E or 0x302F;

    private static bool HasGlyph(ShapingFont font, uint code) => font.HasGlyph(font.Face.FileSpan, code);

    // is_zero_width_char: the font has a glyph for it and the glyph has no advance.
    private static bool IsZeroWidth(ShapingFont font, uint code)
    {
        ReadOnlySpan<byte> data = font.Face.FileSpan;
        return font.TryGetNominalGlyph(data, code, out uint glyph) && font.HorizontalAdvance(data, glyph) == 0;
    }

    // preprocess_text_hangul: walks the text composing and decomposing syllables, remembering the extent of the
    // last syllable output for a tone mark that follows it.
    public override void PreprocessText(ShapePlan plan, ShapingBuffer buffer, ShapingFont font)
    {
        buffer.ClearOutput();
        int start = 0;
        int end = 0;
        int count = buffer.Length;
        buffer.Index = 0;
        while (buffer.Index < count && buffer.Successful)
        {
            uint code = buffer.Current.Codepoint;
            if (IsTone(code))
            {
                PlaceTone(buffer, font, code, start, end);
                start = buffer.OutLength;
                end = start;
                continue;
            }

            start = buffer.OutLength;
            if (IsL(code) && buffer.Index + 1 < count)
            {
                if (IsV(buffer.Info[buffer.Index + 1].Codepoint))
                {
                    end = ComposeJamo(buffer, font, start);
                    if (end < 0)
                    {
                        break;
                    }

                    continue;
                }
            }
            else if (IsCombinedS(code))
            {
                int syllableEnd = DecomposeSyllable(buffer, font, code, start);
                if (syllableEnd == -2)
                {
                    break;
                }

                if (syllableEnd > 0)
                {
                    end = syllableEnd;
                    continue;
                }

                if (HasGlyph(font, code))
                {
                    end = start + 1;
                }
            }

            buffer.NextGlyph();
        }

        buffer.Sync();
    }

    // A tone mark goes before the syllable just output where it has width; with no syllable before it, it gets
    // a dotted circle.
    private static void PlaceTone(ShapingBuffer buffer, ShapingFont font, uint code, int start, int end)
    {
        if (start < end && end == buffer.OutLength)
        {
            buffer.UnsafeToBreakFromOutbuffer(start, buffer.Index);
            if (!buffer.NextGlyph())
            {
                return;
            }

            if (!IsZeroWidth(font, code))
            {
                buffer.MergeOutClusters(start, end + 1);
                GlyphInfo[] info = buffer.OutInfo;
                GlyphInfo tone = info[end];
                Array.Copy(info, start, info, start + 1, end - start);
                info[start] = tone;
            }
        }
        else if (HasGlyph(font, DottedCircle))
        {
            bool zeroWidth = IsZeroWidth(font, code);
            Span<uint> characters = zeroWidth ? [DottedCircle, code] : [code, DottedCircle];
            buffer.ReplaceGlyphs(1, 2, characters);
        }
        else
        {
            buffer.NextGlyph();
        }
    }

    // L, V and maybe T: one syllable where the font has it, else the jamo marked for their features. Returns the
    // syllable's end in the output, -1 where the buffer failed.
    private static int ComposeJamo(ShapingBuffer buffer, ShapingFont font, int start)
    {
        GlyphInfo[] info = buffer.Info;
        int index = buffer.Index;
        uint leading = info[index].Codepoint;
        uint vowel = info[index + 1].Codepoint;
        uint trailing = 0;
        uint trailingIndex = 0;
        if (index + 2 < buffer.Length)
        {
            trailing = info[index + 2].Codepoint;
            if (IsT(trailing))
            {
                trailingIndex = trailing - TBase;
            }
            else
            {
                trailing = 0;
            }
        }

        int length = trailing != 0 ? 3 : 2;
        buffer.UnsafeToBreak(index, index + length);
        if (IsCombiningL(leading) && IsCombiningV(vowel) && (trailing == 0 || IsCombiningT(trailing)))
        {
            uint syllable = SBase + ((leading - LBase) * NCount) + ((vowel - VBase) * TCount) + trailingIndex;
            if (HasGlyph(font, syllable))
            {
                Span<uint> composed = [syllable];
                buffer.ReplaceGlyphs(length, 1, composed);
                return start + 1;
            }
        }

        buffer.Current.ShaperAuxiliary = LeadingJamo;
        buffer.NextGlyph();
        buffer.Current.ShaperAuxiliary = VowelJamo;
        buffer.NextGlyph();
        if (trailing != 0)
        {
            buffer.Current.ShaperAuxiliary = TrailingJamo;
            buffer.NextGlyph();
        }

        int end = start + length;
        if (!buffer.Successful)
        {
            return -1;
        }

        buffer.MergeOutClusters(start, end);
        return end;
    }

    // A precomposed syllable: with a trailing jamo after it, one syllable where the font has it; where the font
    // lacks the syllable, or a trailing jamo follows, its jamo. Returns the syllable's end in the output, 0 where
    // the syllable goes on as it is, -2 where the buffer failed.
    private static int DecomposeSyllable(ShapingBuffer buffer, ShapingFont font, uint syllable, int start)
    {
        GlyphInfo[] info = buffer.Info;
        int index = buffer.Index;
        int count = buffer.Length;
        bool hasGlyph = HasGlyph(font, syllable);
        uint leadingIndex = (syllable - SBase) / NCount;
        uint rest = (syllable - SBase) % NCount;
        uint vowelIndex = rest / TCount;
        uint trailingIndex = rest % TCount;
        bool trailingFollows = trailingIndex == 0 && index + 1 < count;
        if (trailingFollows && IsCombiningT(info[index + 1].Codepoint))
        {
            uint withTrailing = syllable + (info[index + 1].Codepoint - TBase);
            if (HasGlyph(font, withTrailing))
            {
                Span<uint> composed = [withTrailing];
                buffer.ReplaceGlyphs(2, 1, composed);
                return start + 1;
            }

            buffer.UnsafeToBreak(index, index + 2);
        }

        bool trailingJamoFollows = trailingFollows && IsT(info[index + 1].Codepoint);
        if (!hasGlyph || trailingJamoFollows)
        {
            uint leading = LBase + leadingIndex;
            uint vowel = VBase + vowelIndex;
            uint trailing = TBase + trailingIndex;
            if (HasGlyph(font, leading) && HasGlyph(font, vowel) && (trailingIndex == 0 || HasGlyph(font, trailing)))
            {
                int length = trailingIndex != 0 ? 3 : 2;
                Span<uint> decomposed = [leading, vowel, trailing];
                buffer.ReplaceGlyphs(1, length, decomposed[..length]);
                if (hasGlyph && trailingIndex == 0)
                {
                    buffer.NextGlyph();
                    length++;
                }

                if (!buffer.Successful)
                {
                    return -2;
                }

                GlyphInfo[] output = buffer.OutInfo;
                int end = start + length;
                int at = start;
                output[at++].ShaperAuxiliary = LeadingJamo;
                output[at++].ShaperAuxiliary = VowelJamo;
                if (at < end)
                {
                    output[at].ShaperAuxiliary = TrailingJamo;
                }

                buffer.MergeOutClusters(start, end);
                return end;
            }

            if (trailingJamoFollows)
            {
                buffer.UnsafeToBreak(index, index + 2);
            }
        }

        return 0;
    }
}
