using GpuCs.Text.Fonts.Tables;
namespace GpuCs.Text.Fonts;

/// <summary>
/// GSUB's subtables applied at the current glyph (Follows HarfBuzz 14.1.0's src/OT/Layout/GSUB/*.hh and
/// src/hb-ot-layout-gsubgpos.hh, Old MIT License): single, multiple, alternate, ligature, contextual, chained and
/// reverse chained substitution. The 24-bit forms of the contextual and ligature subtables are not read.
/// </summary>
internal static class SubstitutionLookups
{
    public static bool Apply(ref ApplyContext context, int type, int subtable)
    {
        return type switch
        {
            1 => Single(ref context, subtable),
            2 => Multiple(ref context, subtable),
            3 => Alternate(ref context, subtable),
            4 => Ligature(ref context, subtable),
            5 => ContextLookups.Context(ref context, subtable),
            6 => ContextLookups.ChainContext(ref context, subtable),
            8 => ReverseChain(ref context, subtable),
            _ => false,
        };
    }

    /// <summary>
    /// hb_ot_layout_lookup_would_substitute: whether a GSUB lookup would change the glyphs if they stood alone,
    /// with no context before or after them where <paramref name="zeroContext"/> says so.
    /// </summary>
    public static bool WouldSubstitute(ShapingFont font, int lookupIndex, ReadOnlySpan<uint> glyphs, bool zeroContext)
    {
        LayoutTable table = font.Substitution;
        ReadOnlySpan<byte> data = table.Data;
        LayoutLookup? lookup = table.Lookup(data, lookupIndex);
        if (lookup is null || glyphs.Length == 0 || !lookup.Digest.MayHave(glyphs[0]))
        {
            return false;
        }

        for (int i = 0; i < lookup.Subtables.Length; i++)
        {
            if (WouldApply(data, lookup.Types[i], lookup.Subtables[i], glyphs, zeroContext))
            {
                return true;
            }
        }

        return false;
    }

    // Each subtable's would_apply.
    private static bool WouldApply(ReadOnlySpan<byte> data, int type, int subtable, ReadOnlySpan<uint> glyphs,
        bool zeroContext)
    {
        switch (type)
        {
            case 1 or 2 or 3 or 8:
                {
                    if (type == 8 && OpenType.U16(data, subtable) != 1)
                    {
                        return false;
                    }

                    int coverage = OpenType.Offset16(data, subtable, subtable + 2);
                    return glyphs.Length == 1 && OpenType.Coverage(data, coverage, glyphs[0]) != OpenType.NotCovered;
                }

            case 4:
                return LigatureWouldApply(data, subtable, glyphs);

            case 5:
                return ContextLookups.ContextWouldApply(data, subtable, glyphs);

            case 6:
                return ContextLookups.ChainContextWouldApply(data, subtable, glyphs, zeroContext);

            default:
                return false;
        }
    }

    private static bool LigatureWouldApply(ReadOnlySpan<byte> data, int subtable, ReadOnlySpan<uint> glyphs)
    {
        if (OpenType.U16(data, subtable) != 1)
        {
            return false;
        }

        int index = OpenType.Coverage(data, OpenType.Offset16(data, subtable, subtable + 2), glyphs[0]);
        if (index == OpenType.NotCovered)
        {
            return false;
        }

        int set = LayoutApply.OffsetAt(data, subtable, subtable + 4, index);
        int ligatureCount = OpenType.U16(data, set);
        for (int i = 0; i < ligatureCount; i++)
        {
            int ligature = OpenType.Offset16(data, set, set + 2 + (i * 2));
            if (OpenType.U16(data, ligature + 2) != glyphs.Length)
            {
                continue;
            }

            bool matches = true;
            for (int j = 1; j < glyphs.Length && matches; j++)
            {
                matches = OpenType.U16(data, ligature + 2 + (j * 2)) == glyphs[j];
            }

            if (matches)
            {
                return true;
            }
        }

        return false;
    }

    private static bool Single(ref ApplyContext context, int subtable)
    {
        ReadOnlySpan<byte> data = context.Data;
        uint glyph = context.Buffer.Info[context.Buffer.Index].Codepoint;
        int format = OpenType.U16(data, subtable);
        int index = OpenType.Coverage(data, OpenType.Offset16(data, subtable, subtable + 2), glyph);
        if (index == OpenType.NotCovered)
        {
            return false;
        }

        switch (format)
        {
            case 1:
                {
                    uint delta = unchecked((uint)OpenType.S16(data, subtable + 4));
                    context.ReplaceGlyph(unchecked(glyph + delta) & 0xFFFF);
                    return true;
                }

            case 2:
                {
                    if (index >= OpenType.U16(data, subtable + 4))
                    {
                        return false;
                    }

                    context.ReplaceGlyph(OpenType.U16(data, subtable + 6 + (index * 2)));
                    return true;
                }

            default:
                return false;
        }
    }

    private static bool Multiple(ref ApplyContext context, int subtable)
    {
        ReadOnlySpan<byte> data = context.Data;
        ShapingBuffer buffer = context.Buffer;
        if (OpenType.U16(data, subtable) != 1)
        {
            return false;
        }

        int index = OpenType.Coverage(data, OpenType.Offset16(data, subtable, subtable + 2),
            buffer.Info[buffer.Index].Codepoint);
        if (index == OpenType.NotCovered)
        {
            return false;
        }

        int sequence = LayoutApply.OffsetAt(data, subtable, subtable + 4, index);
        int count = OpenType.U16(data, sequence);
        if (count == 1)
        {
            context.ReplaceGlyph(OpenType.U16(data, sequence + 2));
            return true;
        }

        if (count == 0)
        {
            buffer.DeleteGlyph();
            return true;
        }

        int classGuess = buffer.Info[buffer.Index].IsLigature ? GlyphProperties.BaseGlyph : 0;
        int ligatureId = buffer.Info[buffer.Index].LigId;
        for (int i = 0; i < count; i++)
        {
            if (ligatureId == 0)
            {
                buffer.Info[buffer.Index].SetLigPropsForMark(0, i);
            }

            context.OutputGlyphForComponent(OpenType.U16(data, sequence + 2 + (i * 2)), classGuess);
        }

        buffer.SkipGlyph();
        return true;
    }

    private static bool Alternate(ref ApplyContext context, int subtable)
    {
        ReadOnlySpan<byte> data = context.Data;
        ShapingBuffer buffer = context.Buffer;
        if (OpenType.U16(data, subtable) != 1)
        {
            return false;
        }

        int coverage = OpenType.Offset16(data, subtable, subtable + 2);
        uint glyph = buffer.Info[buffer.Index].Codepoint;
        int index = context.Cache is { } cache
            ? cache.Covered(data, coverage, glyph)
            : OpenType.Coverage(data, coverage, glyph);
        if (index == OpenType.NotCovered)
        {
            return false;
        }

        int set = LayoutApply.OffsetAt(data, subtable, subtable + 4, index);
        int count = OpenType.U16(data, set);
        if (count == 0)
        {
            return false;
        }

        uint glyphMask = buffer.Info[buffer.Index].Mask;
        uint lookupMask = context.LookupMask;
        int shift = System.Numerics.BitOperations.TrailingZeroCount(lookupMask);
        uint alternate = (lookupMask & glyphMask) >> shift;
        if (alternate == ShapePlan.MaxValue && context.Random)
        {
            buffer.UnsafeToBreak(0, buffer.Length);
            alternate = (context.RandomNumber() % (uint)count) + 1;
        }

        if (alternate > (uint)count || alternate == 0)
        {
            return false;
        }

        context.ReplaceGlyph(OpenType.U16(data, set + 2 + ((int)(alternate - 1) * 2)));
        return true;
    }

    private static bool Ligature(ref ApplyContext context, int subtable)
    {
        ReadOnlySpan<byte> data = context.Data;
        ShapingBuffer buffer = context.Buffer;
        if (OpenType.U16(data, subtable) != 1)
        {
            return false;
        }

        int coverage = OpenType.Offset16(data, subtable, subtable + 2);
        uint glyph = buffer.Info[buffer.Index].Codepoint;
        int index = context.Cache is { } cache
            ? cache.Covered(data, coverage, glyph)
            : OpenType.Coverage(data, coverage, glyph);
        if (index == OpenType.NotCovered)
        {
            return false;
        }

        int set = LayoutApply.OffsetAt(data, subtable, subtable + 4, index);
        int ligatureCount = OpenType.U16(data, set);
        if (ligatureCount <= 1)
        {
            return LigatureSetApplyAll(ref context, set, ligatureCount);
        }

        context.Context.Reset(ref context, buffer.Index);
        context.Context.SetMatch(MatchKind.Always, 0, -1);
        if (!context.Context.Next(ref context, out _))
        {
            return LigatureSetApplyAll(ref context, set, ligatureCount);
        }

        GlyphInfo secondInfo = buffer.Info[context.Context.Index];
        if (context.Context.MaySkip(ref context, secondInfo) != SkippingIterator.SkipNo)
        {
            return LigatureSetApplyAll(ref context, set, ligatureCount);
        }

        uint second = secondInfo.Codepoint;
        for (int i = 0; i < ligatureCount; i++)
        {
            int ligature = OpenType.Offset16(data, set, set + 2 + (i * 2));
            int components = OpenType.U16(data, ligature + 2);
            if ((components <= 1 || OpenType.U16(data, ligature + 4) == second) &&
                LigatureApply(ref context, ligature))
            {
                return true;
            }
        }

        return false;
    }

    private static bool LigatureSetApplyAll(ref ApplyContext context, int set, int ligatureCount)
    {
        for (int i = 0; i < ligatureCount; i++)
        {
            int ligature = OpenType.Offset16(context.Data, set, set + 2 + (i * 2));
            if (LigatureApply(ref context, ligature))
            {
                return true;
            }
        }

        return false;
    }

    private static bool LigatureApply(ref ApplyContext context, int ligature)
    {
        ReadOnlySpan<byte> data = context.Data;
        uint ligatureGlyph = OpenType.U16(data, ligature);
        int count = OpenType.U16(data, ligature + 2);
        if (count == 0)
        {
            return false;
        }

        if (count == 1)
        {
            context.ReplaceGlyph(ligatureGlyph);
            return true;
        }

        if (count > ApplyContext.MaxContextLength)
        {
            return false;
        }

        if (!LayoutApply.MatchInput(ref context, count, ligature + 4, new Matcher(MatchKind.Glyph, 0),
                out int matchEnd, out int totalComponentCount))
        {
            return false;
        }

        LayoutApply.LigateInput(ref context, count, matchEnd, ligatureGlyph, totalComponentCount);
        return true;
    }

    private static bool ReverseChain(ref ApplyContext context, int subtable)
    {
        ReadOnlySpan<byte> data = context.Data;
        ShapingBuffer buffer = context.Buffer;
        if (OpenType.U16(data, subtable) != 1)
        {
            return false;
        }

        int index = OpenType.Coverage(data, OpenType.Offset16(data, subtable, subtable + 2),
            buffer.Info[buffer.Index].Codepoint);
        if (index == OpenType.NotCovered)
        {
            return false;
        }

        if (context.NestingLevelLeft != ApplyContext.MaxNestingLevel)
        {
            return false;
        }

        int backtrackCount = OpenType.U16(data, subtable + 4);
        int lookaheadField = subtable + 6 + (backtrackCount * 2);
        int lookaheadCount = OpenType.U16(data, lookaheadField);
        int substituteField = lookaheadField + 2 + (lookaheadCount * 2);
        if (index >= OpenType.U16(data, substituteField))
        {
            return false;
        }

        var coverage = new Matcher(MatchKind.Coverage, subtable);
        if (LayoutApply.MatchBacktrack(ref context, backtrackCount, subtable + 6, coverage, out int startIndex) &&
            LayoutApply.MatchLookahead(ref context, lookaheadCount, lookaheadField + 2, coverage, buffer.Index + 1,
                out int endIndex))
        {
            buffer.UnsafeToBreakFromOutbuffer(startIndex, endIndex);
            context.ReplaceGlyphInPlace(OpenType.U16(data, substituteField + 2 + (index * 2)));
            return true;
        }

        return false;
    }
}

/// <summary>
/// The contextual and chained contextual subtables GSUB and GPOS share, formats 1 to 3 (Follows HarfBuzz 14.1.0's
/// src/hb-ot-layout-gsubgpos.hh, Old MIT License).
/// </summary>
internal static class ContextLookups
{
    public static bool Context(ref ApplyContext context, int subtable)
    {
        ReadOnlySpan<byte> data = context.Data;
        uint glyph = context.Buffer.Info[context.Buffer.Index].Codepoint;
        switch (OpenType.U16(data, subtable))
        {
            case 1:
                {
                    int index = OpenType.Coverage(data, OpenType.Offset16(data, subtable, subtable + 2), glyph);
                    if (index == OpenType.NotCovered)
                    {
                        return false;
                    }

                    int ruleSet = LayoutApply.OffsetAt(data, subtable, subtable + 4, index);
                    return LayoutApply.RuleSetApply(ref context, ruleSet, new Matcher(MatchKind.Glyph, 0));
                }

            case 2:
                {
                    int index = OpenType.Coverage(data, OpenType.Offset16(data, subtable, subtable + 2), glyph);
                    if (index == OpenType.NotCovered)
                    {
                        return false;
                    }

                    int classes = OpenType.Offset16(data, subtable, subtable + 4);
                    int glyphClass = OpenType.Class(data, classes, glyph);
                    int ruleSet = LayoutApply.OffsetAt(data, subtable, subtable + 6, glyphClass);
                    return LayoutApply.RuleSetApply(ref context, ruleSet, new Matcher(MatchKind.Class, classes));
                }

            case 3:
                {
                    int glyphCount = OpenType.U16(data, subtable + 2);
                    int first = glyphCount > 0 ? OpenType.Offset16(data, subtable, subtable + 6) : OpenType.Null;
                    if (OpenType.Coverage(data, first, glyph) == OpenType.NotCovered)
                    {
                        return false;
                    }

                    int lookupCount = OpenType.U16(data, subtable + 4);
                    int records = subtable + 6 + (glyphCount * 2);
                    return LayoutApply.ContextApply(ref context, glyphCount, subtable + 8, lookupCount, records,
                        new Matcher(MatchKind.Coverage, subtable));
                }

            default:
                return false;
        }
    }

    /// <summary>The would_apply of the contextual subtable formats: the input alone, matched glyph by glyph.</summary>
    public static bool ContextWouldApply(ReadOnlySpan<byte> data, int subtable, ReadOnlySpan<uint> glyphs)
    {
        switch (OpenType.U16(data, subtable))
        {
            case 1:
                {
                    int index = OpenType.Coverage(data, OpenType.Offset16(data, subtable, subtable + 2), glyphs[0]);
                    int ruleSet = index == OpenType.NotCovered
                        ? OpenType.Null
                        : LayoutApply.OffsetAt(data, subtable, subtable + 4, index);
                    return RuleSetWouldApply(data, ruleSet, glyphs, new Matcher(MatchKind.Glyph, 0));
                }

            case 2:
                {
                    int classes = OpenType.Offset16(data, subtable, subtable + 4);
                    int glyphClass = OpenType.Class(data, classes, glyphs[0]);
                    int ruleSet = LayoutApply.OffsetAt(data, subtable, subtable + 6, glyphClass);
                    return RuleSetWouldApply(data, ruleSet, glyphs, new Matcher(MatchKind.Class, classes));
                }

            case 3:
                {
                    int glyphCount = OpenType.U16(data, subtable + 2);
                    return InputWouldMatch(data, glyphCount, subtable + 8, glyphs,
                        new Matcher(MatchKind.Coverage, subtable));
                }

            default:
                return false;
        }
    }

    /// <summary>
    /// The would_apply of the chained subtable formats: the input alone, and no backtrack or lookahead where
    /// there may be no context.
    /// </summary>
    public static bool ChainContextWouldApply(ReadOnlySpan<byte> data, int subtable, ReadOnlySpan<uint> glyphs,
        bool zeroContext)
    {
        switch (OpenType.U16(data, subtable))
        {
            case 1:
                {
                    int index = OpenType.Coverage(data, OpenType.Offset16(data, subtable, subtable + 2), glyphs[0]);
                    int ruleSet = index == OpenType.NotCovered
                        ? OpenType.Null
                        : LayoutApply.OffsetAt(data, subtable, subtable + 4, index);
                    return ChainRuleSetWouldApply(data, ruleSet, glyphs, zeroContext,
                        new Matcher(MatchKind.Glyph, 0));
                }

            case 2:
                {
                    int inputClasses = OpenType.Offset16(data, subtable, subtable + 6);
                    int inputClass = OpenType.Class(data, inputClasses, glyphs[0]);
                    int ruleSet = LayoutApply.OffsetAt(data, subtable, subtable + 10, inputClass);
                    return ChainRuleSetWouldApply(data, ruleSet, glyphs, zeroContext,
                        new Matcher(MatchKind.Class, inputClasses));
                }

            case 3:
                {
                    ChainRule rule = ChainRule.ReadCoverages(data, subtable);
                    bool contextAllowed = !zeroContext || (rule.BacktrackCount == 0 && rule.LookaheadCount == 0);
                    return contextAllowed && InputWouldMatch(data, rule.InputCount, rule.Input, glyphs,
                        new Matcher(MatchKind.Coverage, subtable));
                }

            default:
                return false;
        }
    }

    private static bool RuleSetWouldApply(ReadOnlySpan<byte> data, int ruleSet, ReadOnlySpan<uint> glyphs,
        Matcher matcher)
    {
        int ruleCount = OpenType.U16(data, ruleSet);
        for (int i = 0; i < ruleCount; i++)
        {
            int rule = OpenType.Offset16(data, ruleSet, ruleSet + 2 + (i * 2));
            if (InputWouldMatch(data, OpenType.U16(data, rule), rule + 4, glyphs, matcher))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ChainRuleSetWouldApply(ReadOnlySpan<byte> data, int ruleSet, ReadOnlySpan<uint> glyphs,
        bool zeroContext, Matcher matcher)
    {
        int ruleCount = OpenType.U16(data, ruleSet);
        for (int i = 0; i < ruleCount; i++)
        {
            ChainRule rule = ChainRule.Read(data, OpenType.Offset16(data, ruleSet, ruleSet + 2 + (i * 2)));
            bool contextAllowed = !zeroContext || (rule.BacktrackCount == 0 && rule.LookaheadCount == 0);
            if (contextAllowed && InputWouldMatch(data, rule.InputCount, rule.Input, glyphs, matcher))
            {
                return true;
            }
        }

        return false;
    }

    // would_match_input: the count is the glyphs', and each glyph after the first matches its input value.
    private static bool InputWouldMatch(ReadOnlySpan<byte> data, int count, int input, ReadOnlySpan<uint> glyphs,
        Matcher matcher)
    {
        if (count != glyphs.Length)
        {
            return false;
        }

        for (int i = 1; i < count; i++)
        {
            uint value = OpenType.U16(data, input + ((i - 1) * 2));
            bool matches = matcher.Kind switch
            {
                MatchKind.Glyph => glyphs[i] == value,
                MatchKind.Class => (uint)OpenType.Class(data, matcher.Data, glyphs[i]) == value,
                _ => OpenType.Coverage(data, OpenType.Resolve(matcher.Data, value), glyphs[i])
                    != OpenType.NotCovered,
            };
            if (!matches)
            {
                return false;
            }
        }

        return true;
    }

    public static bool ChainContext(ref ApplyContext context, int subtable)
    {
        ReadOnlySpan<byte> data = context.Data;
        uint glyph = context.Buffer.Info[context.Buffer.Index].Codepoint;
        switch (OpenType.U16(data, subtable))
        {
            case 1:
                {
                    int index = OpenType.Coverage(data, OpenType.Offset16(data, subtable, subtable + 2), glyph);
                    if (index == OpenType.NotCovered)
                    {
                        return false;
                    }

                    int ruleSet = LayoutApply.OffsetAt(data, subtable, subtable + 4, index);
                    var matcher = new Matcher(MatchKind.Glyph, 0);
                    return LayoutApply.ChainRuleSetApply(ref context, ruleSet, matcher, matcher, matcher);
                }

            case 2:
                {
                    int index = OpenType.Coverage(data, OpenType.Offset16(data, subtable, subtable + 2), glyph);
                    if (index == OpenType.NotCovered)
                    {
                        return false;
                    }

                    int backtrackClasses = OpenType.Offset16(data, subtable, subtable + 4);
                    int inputClasses = OpenType.Offset16(data, subtable, subtable + 6);
                    int lookaheadClasses = OpenType.Offset16(data, subtable, subtable + 8);
                    int inputClass = OpenType.Class(data, inputClasses, glyph);
                    int ruleSet = LayoutApply.OffsetAt(data, subtable, subtable + 10, inputClass);
                    return LayoutApply.ChainRuleSetApply(ref context, ruleSet,
                        new Matcher(MatchKind.Class, backtrackClasses), new Matcher(MatchKind.Class, inputClasses),
                        new Matcher(MatchKind.Class, lookaheadClasses));
                }

            case 3:
                {
                    ChainRule rule = ChainRule.ReadCoverages(data, subtable);
                    int first = rule.InputCount > 0 ? OpenType.Offset16(data, subtable, rule.Input - 2) : OpenType.Null;
                    if (OpenType.Coverage(data, first, glyph) == OpenType.NotCovered)
                    {
                        return false;
                    }

                    var matcher = new Matcher(MatchKind.Coverage, subtable);
                    return LayoutApply.ChainContextApply(ref context, rule, matcher, matcher, matcher);
                }

            default:
                return false;
        }
    }
}
