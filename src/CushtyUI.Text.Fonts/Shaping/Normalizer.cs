using CushtyUI.Text.Fonts.Tables;
namespace CushtyUI.Text.Fonts;

/// <summary>
/// Normalizes the text towards what the font can draw, as HarfBuzz does before substitution (Follows HarfBuzz
/// 14.1.0's src/hb-ot-shape-normalize.cc, Old MIT License): decomposes characters the font lacks into ones it has,
/// sorts marks by combining class, then composes again where the font has the composite. Each character's glyph is
/// found on the way and kept in <see cref="GlyphInfo.Var1"/> until glyphs are mapped.
/// </summary>
internal static class Normalizer
{
    private const int MaxCombiningMarks = 32;

    public static void Normalize(ShapePlan plan, ShapingBuffer buffer, ShapingFont font)
    {
        if (buffer.Length == 0)
        {
            return;
        }

        ReadOnlySpan<byte> data = font.Face.FileSpan;
        NormalizationMode mode = plan.Shaper.Normalization;
        if (mode == NormalizationMode.Auto)
        {
            mode = NormalizationMode.ComposedDiacritics;
        }

        bool alwaysShortCircuit = mode == NormalizationMode.None;
        bool mightShortCircuit = alwaysShortCircuit ||
            (mode != NormalizationMode.Decomposed && mode != NormalizationMode.ComposedDiacriticsNoShortCircuit);
        bool allSimple = Decompose(plan, buffer, font, data, mightShortCircuit, alwaysShortCircuit);
        if (!allSimple)
        {
            Reorder(plan, buffer);
        }

        if ((buffer.Scratch & ScratchFlags.HasCgj) != 0)
        {
            UnhideCombiningGraphemeJoiners(buffer);
        }

        if (!allSimple && buffer.Successful &&
            mode is NormalizationMode.ComposedDiacritics or NormalizationMode.ComposedDiacriticsNoShortCircuit)
        {
            Recompose(plan, buffer, font, data);
        }
    }

    // First round: decompose, each cluster of a base and its marks at a time.
    private static bool Decompose(ShapePlan plan, ShapingBuffer buffer, ShapingFont font, ReadOnlySpan<byte> data,
        bool mightShortCircuit, bool alwaysShortCircuit)
    {
        bool allSimple = true;
        buffer.ClearOutput();
        int count = buffer.Length;
        buffer.Index = 0;
        do
        {
            int end;
            for (end = buffer.Index + 1; end < count; end++)
            {
                if (buffer.Info[end].IsUnicodeMark)
                {
                    break;
                }
            }

            if (end < count)
            {
                end--;
            }

            if (mightShortCircuit)
            {
                int done = 0;
                GlyphInfo[] info = buffer.Info;
                for (int i = buffer.Index; i < end; i++)
                {
                    if (!font.TryGetNominalGlyph(data, info[i].Codepoint, out uint glyph))
                    {
                        break;
                    }

                    info[i].Var1 = glyph;
                    done++;
                }

                if (!buffer.NextGlyphs(done))
                {
                    break;
                }
            }

            while (buffer.Index < end && buffer.Successful)
            {
                DecomposeCurrentCharacter(plan, buffer, font, data, mightShortCircuit);
            }

            if (buffer.Index == count || !buffer.Successful)
            {
                break;
            }

            allSimple = false;
            for (end = buffer.Index + 1; end < count; end++)
            {
                if (!buffer.Info[end].IsUnicodeMark)
                {
                    break;
                }
            }

            DecomposeMultiCharacterCluster(plan, buffer, font, data, end, alwaysShortCircuit);
        }
        while (buffer.Index < count && buffer.Successful);
        buffer.Sync();
        return allSimple;
    }

    private static void OutputCharacter(ShapingBuffer buffer, uint character, uint glyph)
    {
        buffer.Current.Var1 = glyph;
        buffer.OutputGlyph(character);
        TextShaper.SetUnicodeProps(ref buffer.Previous, buffer);
    }

    private static void NextCharacter(ShapingBuffer buffer, uint glyph)
    {
        buffer.Current.Var1 = glyph;
        buffer.NextGlyph();
    }

    // decompose: as far down as the font has glyphs for; the shortest way when short-circuiting.
    private static int DecomposeCharacter(ShapePlan plan, ShapingBuffer buffer, ShapingFont font,
        ReadOnlySpan<byte> data, bool shortest, uint composite)
    {
        uint secondGlyph = 0;
        if (!plan.Shaper.Decompose(plan, font, composite, out uint first, out uint second) ||
            (second != 0 && !font.TryGetNominalGlyph(data, second, out secondGlyph)))
        {
            return 0;
        }

        bool hasFirst = font.TryGetNominalGlyph(data, first, out uint firstGlyph);
        if (shortest && hasFirst)
        {
            OutputCharacter(buffer, first, firstGlyph);
            if (second != 0)
            {
                OutputCharacter(buffer, second, secondGlyph);
                return 2;
            }

            return 1;
        }

        int deeper = DecomposeCharacter(plan, buffer, font, data, shortest, first);
        if (deeper != 0)
        {
            if (second != 0)
            {
                OutputCharacter(buffer, second, secondGlyph);
                return deeper + 1;
            }

            return deeper;
        }

        if (hasFirst)
        {
            OutputCharacter(buffer, first, firstGlyph);
            if (second != 0)
            {
                OutputCharacter(buffer, second, secondGlyph);
                return 2;
            }

            return 1;
        }

        return 0;
    }

    private static void DecomposeCurrentCharacter(ShapePlan plan, ShapingBuffer buffer, ShapingFont font,
        ReadOnlySpan<byte> data, bool shortest)
    {
        uint character = buffer.Current.Codepoint;
        uint glyph = 0;
        if (shortest && font.TryGetNominalGlyph(data, character, out glyph))
        {
            NextCharacter(buffer, glyph);
            return;
        }

        if (DecomposeCharacter(plan, buffer, font, data, shortest, character) != 0)
        {
            buffer.SkipGlyph();
            return;
        }

        if (!shortest && font.TryGetNominalGlyph(data, character, out glyph))
        {
            NextCharacter(buffer, glyph);
            return;
        }

        if (buffer.Current.IsUnicodeSpace)
        {
            int spaceType = TextShaper.SpaceFallbackType(character);
            if (spaceType != SpaceTypes.NotSpace && font.TryGetNominalGlyph(data, 0x0020, out uint spaceGlyph))
            {
                ref GlyphInfo current = ref buffer.Current;
                current.UnicodeProps = (ushort)((spaceType << 8) | (current.UnicodeProps & 0xFF));
                NextCharacter(buffer, spaceGlyph);
                buffer.Scratch |= ScratchFlags.HasSpaceFallback;
                return;
            }
        }

        if (character == 0x2011)
        {
            if (font.TryGetNominalGlyph(data, 0x2010, out uint hyphen))
            {
                NextCharacter(buffer, hyphen);
                return;
            }
        }

        NextCharacter(buffer, glyph);
    }

    private static void HandleVariationSelectorCluster(ShapingBuffer buffer, ShapingFont font,
        ReadOnlySpan<byte> data, int end)
    {
        while (buffer.Index < end - 1 && buffer.Successful)
        {
            if (TextShaper.IsVariationSelector(buffer.Info[buffer.Index + 1].Codepoint))
            {
                uint character = buffer.Current.Codepoint;
                uint selector = buffer.Info[buffer.Index + 1].Codepoint;
                if (font.TryGetVariationGlyph(data, character, selector, out uint variant))
                {
                    buffer.Current.Var1 = variant;
                    buffer.ReplaceGlyphs(2, 1, [character]);
                }
                else
                {
                    SetGlyph(ref buffer.Current, font, data);
                    buffer.NextGlyph();
                    buffer.Scratch |= ScratchFlags.HasVariationSelectorFallback;
                    buffer.Current.SetVariationSelector(true);
                    SetGlyph(ref buffer.Current, font, data);
                    buffer.NextGlyph();
                }

                while (buffer.Index < end && buffer.Successful &&
                    TextShaper.IsVariationSelector(buffer.Current.Codepoint))
                {
                    SetGlyph(ref buffer.Current, font, data);
                    buffer.NextGlyph();
                }
            }
            else
            {
                SetGlyph(ref buffer.Current, font, data);
                buffer.NextGlyph();
            }
        }

        if (buffer.Index < end)
        {
            SetGlyph(ref buffer.Current, font, data);
            buffer.NextGlyph();
        }
    }

    private static void SetGlyph(ref GlyphInfo info, ShapingFont font, ReadOnlySpan<byte> data)
    {
        font.TryGetNominalGlyph(data, info.Codepoint, out uint glyph);
        info.Var1 = glyph;
    }

    private static void DecomposeMultiCharacterCluster(ShapePlan plan, ShapingBuffer buffer, ShapingFont font,
        ReadOnlySpan<byte> data, int end, bool shortCircuit)
    {
        for (int i = buffer.Index; i < end && buffer.Successful; i++)
        {
            if (TextShaper.IsVariationSelector(buffer.Info[i].Codepoint))
            {
                HandleVariationSelectorCluster(buffer, font, data, end);
                return;
            }
        }

        while (buffer.Index < end && buffer.Successful)
        {
            DecomposeCurrentCharacter(plan, buffer, font, data, shortCircuit);
        }
    }

    // Second round: each run of marks sorted by modified combining class.
    private static void Reorder(ShapePlan plan, ShapingBuffer buffer)
    {
        int count = buffer.Length;
        GlyphInfo[] info = buffer.Info;
        for (int i = 0; i < count; i++)
        {
            if (info[i].ModifiedCombiningClass == 0)
            {
                continue;
            }

            int end;
            for (end = i + 1; end < count; end++)
            {
                if (info[end].ModifiedCombiningClass == 0)
                {
                    break;
                }
            }

            if (end - i > MaxCombiningMarks)
            {
                i = end;
                continue;
            }

            buffer.SortByCombiningClass(i, end);
            if (plan.Shaper.ReordersMarks)
            {
                plan.Shaper.ReorderMarks(plan, buffer, i, end);
            }

            i = end;
        }
    }

    // A combining grapheme joiner is hidden only where it keeps marks from being reordered.
    private static void UnhideCombiningGraphemeJoiners(ShapingBuffer buffer)
    {
        GlyphInfo[] info = buffer.Info;
        for (int i = 1; i + 1 < buffer.Length; i++)
        {
            if (info[i].Codepoint == 0x034F &&
                (info[i + 1].ModifiedCombiningClass == 0 ||
                    info[i - 1].ModifiedCombiningClass <= info[i + 1].ModifiedCombiningClass))
            {
                info[i].UnicodeProps &= unchecked((ushort)~UnicodeProperties.Hidden);
            }
        }
    }

    // Third round: marks composed with their starter where the font has the composite.
    private static void Recompose(ShapePlan plan, ShapingBuffer buffer, ShapingFont font, ReadOnlySpan<byte> data)
    {
        buffer.ClearOutput();
        int count = buffer.Length;
        int starter = 0;
        buffer.NextGlyph();
        while (buffer.Index < count)
        {
            if (buffer.Current.IsUnicodeMark &&
                (starter == buffer.OutLength - 1 ||
                    buffer.Previous.ModifiedCombiningClass < buffer.Current.ModifiedCombiningClass) &&
                plan.Shaper.Compose(plan, buffer.OutInfo[starter].Codepoint, buffer.Current.Codepoint,
                    out uint composed) &&
                font.TryGetNominalGlyph(data, composed, out uint glyph))
            {
                if (!buffer.NextGlyph())
                {
                    break;
                }

                buffer.MergeOutClusters(starter, buffer.OutLength);
                buffer.OutLength--;
                buffer.OutInfo[starter].Codepoint = composed;
                buffer.OutInfo[starter].Var1 = glyph;
                TextShaper.SetUnicodeProps(ref buffer.OutInfo[starter], buffer);
                continue;
            }

            if (!buffer.NextGlyph())
            {
                break;
            }

            if (buffer.Previous.ModifiedCombiningClass == 0)
            {
                starter = buffer.OutLength - 1;
            }
        }

        buffer.Sync();
    }
}
