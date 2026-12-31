using CushtyUI.Text.Fonts.Tables;
using System.Runtime.CompilerServices;
namespace CushtyUI.Text.Fonts;

/// <summary>A match function and the data it reads, one of the three a chained rule uses.</summary>
internal readonly record struct Matcher(MatchKind Kind, int Data)
{
    /// <summary>Whether a rule's <paramref name="value"/> is of <paramref name="glyph"/>, outside a buffer.</summary>
    public bool Matches(ReadOnlySpan<byte> data, uint glyph, uint value)
    {
        return Kind switch
        {
            MatchKind.Glyph => glyph == value,
            MatchKind.Class => (uint)OpenType.Class(data, Data, glyph) == value,
            _ => OpenType.Coverage(data, OpenType.Resolve(Data, value), glyph) != OpenType.NotCovered,
        };
    }
}

/// <summary>
/// Applies GSUB and GPOS lookups to a buffer: the walk over the buffer, the matching of a rule's input, context and
/// lookahead, and the lookups a rule applies at the positions it matched (Follows HarfBuzz 14.1.0's
/// src/hb-ot-layout-gsubgpos.hh and src/hb-ot-layout.cc, Old MIT License). The subtables themselves are in
/// <see cref="SubstitutionLookups"/> and <see cref="PositioningLookups"/>.
/// </summary>
internal static class LayoutApply
{
    /// <summary>apply_string: a lookup over the whole buffer, forward or, for a reverse lookup, backward.</summary>
    public static bool ApplyString(ref ApplyContext context, LayoutLookup lookup)
    {
        ShapingBuffer buffer = context.Buffer;
        if (buffer.Length == 0 || context.LookupMask == 0)
        {
            return false;
        }

        context.SetLookupProps(lookup.Props);
        bool applied;
        if (!lookup.IsReverse)
        {
            if (!context.IsPositioning)
            {
                buffer.ClearOutput();
            }

            buffer.Index = 0;
            applied = ApplyForward(ref context, lookup);
            if (!context.IsPositioning)
            {
                buffer.Sync();
            }
        }
        else
        {
            buffer.Index = buffer.Length - 1;
            applied = ApplyBackward(ref context, lookup);
        }

        return applied;
    }

    private static bool ApplyForward(ref ApplyContext context, LayoutLookup lookup)
    {
        bool applied = false;
        ShapingBuffer buffer = context.Buffer;
        GlyphDigest digest = lookup.Digest;
        while (buffer.Successful)
        {
            GlyphInfo[] info = buffer.Info;
            int next = buffer.Index;
            while (next < buffer.Length &&
                !(digest.MayHave(info[next].Codepoint) && (info[next].Mask & context.LookupMask) != 0 &&
                    context.CheckGlyphProperty(info[next], context.LookupProps)))
            {
                next++;
            }

            if (next > buffer.Index && !buffer.NextGlyphs(next - buffer.Index))
            {
                break;
            }

            if (buffer.Index >= buffer.Length)
            {
                break;
            }

            if (ApplyOnce(ref context, lookup))
            {
                applied = true;
            }
            else
            {
                buffer.NextGlyph();
            }
        }

        return applied;
    }

    private static bool ApplyBackward(ref ApplyContext context, LayoutLookup lookup)
    {
        bool applied = false;
        ShapingBuffer buffer = context.Buffer;
        do
        {
            GlyphInfo current = buffer.Info[buffer.Index];
            if (lookup.Digest.MayHave(current.Codepoint) && (current.Mask & context.LookupMask) != 0 &&
                context.CheckGlyphProperty(current, context.LookupProps))
            {
                applied |= ApplyOnce(ref context, lookup);
            }

            buffer.Index--;
        }
        while (buffer.Index >= 0);
        return applied;
    }

    /// <summary>
    /// The lookup at the current glyph: its first subtable that applies, the accelerator's apply. A subtable's first
    /// coverage is looked up here, once, and its index handed on.
    /// </summary>
    public static bool ApplyOnce(ref ApplyContext context, LayoutLookup lookup)
    {
        uint glyph = context.Buffer.Info[context.Buffer.Index].Codepoint;
        LookupSubtable[] subtables = lookup.Subtables;
        for (int i = 0; i < subtables.Length; i++)
        {
            ref readonly LookupSubtable subtable = ref subtables[i];
            if (!subtable.Digest.MayHave(glyph))
            {
                continue;
            }

            context.Cache = lookup.Cache(i);
            context.Chain = subtable.Chain;
            int index = context.Cache is { } cache
                ? cache.Covered(context.Data, subtable.Coverage, glyph)
                : subtable.Coverage.Index(context.Data, glyph);
            if (index == OpenType.NotCovered)
            {
                continue;
            }

            bool applied = context.IsPositioning
                ? PositioningLookups.Apply(ref context, subtable.Type, subtable.Offset, index)
                : SubstitutionLookups.Apply(ref context, subtable.Type, subtable.Offset, index);
            if (applied)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>recurse and dispatch_recurse_func: a rule's lookup applied at the current glyph.</summary>
    public static bool Recurse(ref ApplyContext context, int lookupIndex)
    {
        ShapingBuffer buffer = context.Buffer;
        if (context.NestingLevelLeft == 0)
        {
            buffer.Successful = false;
            return false;
        }

        buffer.MaxOperations--;
        if (buffer.MaxOperations < 0)
        {
            buffer.Successful = false;
            return false;
        }

        context.NestingLevelLeft--;
        LayoutLookup? lookup = context.Table!.Lookup(context.Data, lookupIndex);
        int savedProps = context.LookupProps;
        int savedIndex = context.LookupIndex;
        int savedStart = context.MatchStart;
        context.LookupIndex = lookupIndex;
        context.SetLookupProps(lookup?.Props ?? 0);
        context.MatchStart = (ApplyContext.MaxNestingLevel - context.NestingLevelLeft) * ApplyContext.MaxContextLength;
        bool applied = lookup is not null && ApplyOnce(ref context, lookup);
        context.LookupIndex = savedIndex;
        context.SetLookupProps(savedProps);
        context.MatchStart = savedStart;
        context.NestingLevelLeft++;
        return applied;
    }

    /// <summary>
    /// match_input: whether the glyphs after the current one match a rule's input, <paramref name="count"/> of them
    /// with the current one, their values from <paramref name="input"/>; their positions go in the match positions.
    /// </summary>
    public static bool MatchInput(ref ApplyContext context, int count, int input, Matcher matcher, out int endPosition,
        out int totalComponentCount)
    {
        ShapingBuffer buffer = context.Buffer;
        totalComponentCount = 0;
        if (count == 1)
        {
            endPosition = buffer.Index + 1;
            context.Position(0) = buffer.Index;
            totalComponentCount = buffer.Info[buffer.Index].LigNumComps;
            return true;
        }

        endPosition = 0;
        if (count > ApplyContext.MaxContextLength)
        {
            return false;
        }

        context.Input.Reset(ref context, buffer.Index);
        context.Input.SetMatch(matcher.Kind, matcher.Data, input);
        GlyphInfo current = buffer.Info[buffer.Index];
        int firstLigId = current.LigId;
        int firstLigComp = current.LigComp;
        const int NotChecked = 0;
        const int MayNotSkip = 1;
        const int MaySkip = 2;
        int ligatureBase = NotChecked;
        for (int i = 1; i < count; i++)
        {
            if (!context.Input.Next(ref context, out int unsafeTo))
            {
                endPosition = unsafeTo;
                return false;
            }

            int index = context.Input.Index;
            context.Position(i) = index;
            GlyphInfo info = buffer.Info[index];
            int thisLigId = info.LigId;
            int thisLigComp = info.LigComp;
            if (firstLigId != 0 && firstLigComp != 0)
            {
                if (firstLigId != thisLigId || firstLigComp != thisLigComp)
                {
                    if (ligatureBase == NotChecked)
                    {
                        bool found = false;
                        GlyphInfo[] outInfo = buffer.OutInfo;
                        int back = buffer.OutLength;
                        while (back > 0 && outInfo[back - 1].LigId == firstLigId)
                        {
                            if (outInfo[back - 1].LigComp == 0)
                            {
                                back--;
                                found = true;
                                break;
                            }

                            back--;
                        }

                        bool skippable = found &&
                            context.Input.MaySkip(ref context, outInfo[back]) == SkippingIterator.SkipYes;
                        ligatureBase = skippable ? MaySkip : MayNotSkip;
                    }

                    if (ligatureBase == MayNotSkip)
                    {
                        return false;
                    }
                }
            }
            else if (thisLigId != 0 && thisLigComp != 0 && thisLigId != firstLigId)
            {
                return false;
            }

            totalComponentCount += info.LigNumComps;
        }

        endPosition = context.Input.Index + 1;
        totalComponentCount += current.LigNumComps;
        context.Position(0) = buffer.Index;
        return true;
    }

    /// <summary>ligate_input: replaces the matched glyphs with a ligature, keeping marks between them.</summary>
    public static void LigateInput(ref ApplyContext context, int count, int matchEnd, uint ligatureGlyph,
        int totalComponentCount)
    {
        ShapingBuffer buffer = context.Buffer;
        buffer.MergeClusters(buffer.Index, matchEnd);
        bool isBaseLigature = buffer.Info[context.Position(0)].IsBaseGlyph;
        bool isMarkLigature = buffer.Info[context.Position(0)].IsMark;
        for (int i = 1; i < count; i++)
        {
            if (!buffer.Info[context.Position(i)].IsMark)
            {
                isBaseLigature = false;
                isMarkLigature = false;
                break;
            }
        }

        bool isLigature = !isBaseLigature && !isMarkLigature;
        int classGuess = isLigature ? GlyphProperties.Ligature : 0;
        int ligatureId = isLigature ? AllocateLigatureId(buffer) : 0;
        int lastLigId = buffer.Info[buffer.Index].LigId;
        int lastComponentCount = buffer.Info[buffer.Index].LigNumComps;
        int componentsSoFar = lastComponentCount;
        if (isLigature)
        {
            ref GlyphInfo current = ref buffer.Info[buffer.Index];
            current.SetLigPropsForLigature(ligatureId, totalComponentCount);
            if (current.GeneralCategory == GeneralCategories.NonSpacingMark)
            {
                current.SetGeneralCategory(GeneralCategories.OtherLetter);
            }
        }

        context.ReplaceGlyphWithLigature(ligatureGlyph, classGuess);
        for (int i = 1; i < count; i++)
        {
            while (buffer.Index < context.Position(i) && buffer.Successful)
            {
                if (isLigature)
                {
                    ref GlyphInfo mark = ref buffer.Info[buffer.Index];
                    int thisComponent = mark.LigComp;
                    if (thisComponent == 0)
                    {
                        thisComponent = lastComponentCount;
                    }

                    int newComponent = componentsSoFar - lastComponentCount +
                        Math.Min(thisComponent, lastComponentCount);
                    mark.SetLigPropsForMark(ligatureId, newComponent);
                }

                buffer.NextGlyph();
            }

            lastLigId = buffer.Info[buffer.Index].LigId;
            lastComponentCount = buffer.Info[buffer.Index].LigNumComps;
            componentsSoFar += lastComponentCount;
            buffer.Index++;
        }

        if (!isMarkLigature && lastLigId != 0)
        {
            for (int i = buffer.Index; i < buffer.Length; i++)
            {
                ref GlyphInfo info = ref buffer.Info[i];
                if (lastLigId != info.LigId)
                {
                    break;
                }

                int thisComponent = info.LigComp;
                if (thisComponent == 0)
                {
                    break;
                }

                int newComponent = componentsSoFar - lastComponentCount + Math.Min(thisComponent, lastComponentCount);
                info.SetLigPropsForMark(ligatureId, newComponent);
            }
        }
    }

    private static int AllocateLigatureId(ShapingBuffer buffer)
    {
        int ligatureId;
        do
        {
            ligatureId = (int)(buffer.NextSerial() & 7);
        }
        while (ligatureId == 0);
        return ligatureId;
    }

    public static bool MatchBacktrack(ref ApplyContext context, int count, int backtrack, Matcher matcher,
        out int matchStart)
    {
        if (count == 0)
        {
            matchStart = context.Buffer.BacktrackLength;
            return true;
        }

        context.Context.ResetBack(ref context, context.Buffer.BacktrackLength);
        context.Context.SetMatch(matcher.Kind, matcher.Data, backtrack);
        for (int i = 0; i < count; i++)
        {
            if (!context.Context.Prev(ref context, out int unsafeFrom))
            {
                matchStart = unsafeFrom;
                return false;
            }
        }

        matchStart = context.Context.Index;
        return true;
    }

    public static bool MatchLookahead(ref ApplyContext context, int count, int lookahead, Matcher matcher,
        int startIndex, out int endIndex)
    {
        if (count == 0)
        {
            endIndex = startIndex;
            return true;
        }

        context.Context.Reset(ref context, startIndex - 1);
        context.Context.SetMatch(matcher.Kind, matcher.Data, lookahead);
        for (int i = 0; i < count; i++)
        {
            if (!context.Context.Next(ref context, out int unsafeTo))
            {
                endIndex = unsafeTo;
                return false;
            }
        }

        endIndex = context.Context.Index + 1;
        return true;
    }

    /// <summary>apply_lookup: a rule's lookup records applied at the positions its input matched.</summary>
    public static void ApplyLookup(ref ApplyContext context, int count, int lookupCount, int records, int matchEnd)
    {
        ShapingBuffer buffer = context.Buffer;
        int end;
        {
            int backtrackLength = buffer.BacktrackLength;
            end = backtrackLength + matchEnd - buffer.Index;
            int shift = backtrackLength - buffer.Index;
            for (int j = 0; j < count; j++)
            {
                context.Position(j) += shift;
            }
        }

        for (int i = 0; i < lookupCount && buffer.Successful; i++)
        {
            int record = records + (i * 4);
            int sequenceIndex = OpenType.U16(context.Data, record);
            int lookupIndex = OpenType.U16(context.Data, record + 2);
            if (sequenceIndex >= count)
            {
                continue;
            }

            int originalLength = buffer.BacktrackLength + buffer.LookaheadLength;
            if (context.Position(sequenceIndex) >= originalLength)
            {
                continue;
            }

            if (!buffer.MoveTo(context.Position(sequenceIndex)))
            {
                break;
            }

            if (buffer.MaxOperations <= 0)
            {
                break;
            }

            if (!Recurse(ref context, lookupIndex))
            {
                continue;
            }

            int newLength = buffer.BacktrackLength + buffer.LookaheadLength;
            int delta = newLength - originalLength;
            if (delta == 0)
            {
                continue;
            }

            end += delta;
            if (end < context.Position(sequenceIndex))
            {
                delta += context.Position(sequenceIndex) - end;
                end = context.Position(sequenceIndex);
            }

            int next = sequenceIndex + 1;
            if (delta > 0)
            {
                if (delta + count > ApplyContext.MaxContextLength)
                {
                    break;
                }
            }
            else
            {
                delta = Math.Max(delta, next - count);
                next -= delta;
            }

            Array.Copy(context.MatchPositions, context.MatchStart + next, context.MatchPositions,
                context.MatchStart + next + delta, count - next);
            next += delta;
            count += delta;
            for (int j = sequenceIndex + 1; j < next; j++)
            {
                context.Position(j) = context.Position(j - 1) + 1;
            }

            for (; next < count; next++)
            {
                context.Position(next) += delta;
            }
        }

        buffer.MoveTo(end);
    }

    /// <summary>context_apply_lookup: one rule of a contextual subtable.</summary>
    public static bool ContextApply(ref ApplyContext context, int inputCount, int input, int lookupCount,
        int records, Matcher matcher)
    {
        if (inputCount > ApplyContext.MaxContextLength)
        {
            return false;
        }

        if (MatchInput(ref context, inputCount, input, matcher, out int matchEnd, out _))
        {
            context.Buffer.UnsafeToBreak(context.Buffer.Index, matchEnd);
            ApplyLookup(ref context, inputCount, lookupCount, records, matchEnd);
            return true;
        }

        return false;
    }

    /// <summary>chain_context_apply_lookup: one rule of a chained contextual subtable.</summary>
    public static bool ChainContextApply(ref ApplyContext context, in ChainRule rule, Matcher backtrack,
        Matcher input, Matcher lookahead)
    {
        if (rule.InputCount > ApplyContext.MaxContextLength)
        {
            return false;
        }

        int startIndex = context.Buffer.OutLength;
        if (!MatchInput(ref context, rule.InputCount, rule.Input, input, out int matchEnd, out _))
        {
            return false;
        }

        if (!MatchLookahead(ref context, rule.LookaheadCount, rule.Lookahead, lookahead, matchEnd, out int endIndex))
        {
            return false;
        }

        if (!MatchBacktrack(ref context, rule.BacktrackCount, rule.Backtrack, backtrack, out startIndex))
        {
            return false;
        }

        context.Buffer.UnsafeToBreakFromOutbuffer(startIndex, endIndex);
        ApplyLookup(ref context, rule.InputCount, rule.LookupCount, rule.Records, matchEnd);
        return true;
    }

    /// <summary>A Rule of a contextual subtable at <paramref name="rule"/>.</summary>
    public static bool RuleApply(ref ApplyContext context, int rule, Matcher matcher)
    {
        int inputCount = OpenType.U16(context.Data, rule);
        int lookupCount = OpenType.U16(context.Data, rule + 2);
        int records = rule + 4 + (Math.Max(inputCount - 1, 0) * 2);
        return ContextApply(ref context, inputCount, rule + 4, lookupCount, records, matcher);
    }

    /// <summary>RuleSet::apply, its rules tried in order, with HarfBuzz's quick test of the next two glyphs.</summary>
    public static bool RuleSetApply(ref ApplyContext context, int ruleSet, Matcher matcher)
    {
        ReadOnlySpan<byte> data = context.Data;
        int ruleCount = OpenType.U16(data, ruleSet);
        if (ruleCount <= 4)
        {
            return RuleSetApplyAll(ref context, ruleSet, ruleCount, matcher, onlySingles: false);
        }

        ShapingBuffer buffer = context.Buffer;
        context.Context.Reset(ref context, buffer.Index);
        context.Context.SetMatch(MatchKind.Always, 0, -1);
        if (!context.Context.Next(ref context, out _))
        {
            return RuleSetApplyAll(ref context, ruleSet, ruleCount, matcher, onlySingles: true);
        }

        if (context.Context.MaySkip(ref context, buffer.Info[context.Context.Index]) != SkippingIterator.SkipNo)
        {
            return RuleSetApplyAll(ref context, ruleSet, ruleCount, matcher, onlySingles: false);
        }

        uint first = buffer.Info[context.Context.Index].Codepoint;
        bool hasSecond = context.Context.Next(ref context, out _);
        if (hasSecond &&
            context.Context.MaySkip(ref context, buffer.Info[context.Context.Index]) != SkippingIterator.SkipNo)
        {
            return RuleSetApplyAll(ref context, ruleSet, ruleCount, matcher, onlySingles: false);
        }

        uint second = hasSecond ? buffer.Info[context.Context.Index].Codepoint : 0;
        for (int i = 0; i < ruleCount; i++)
        {
            int rule = OpenType.Offset16(data, ruleSet, ruleSet + 2 + (i * 2));
            int inputCount = OpenType.U16(data, rule);
            uint firstValue = OpenType.U16(data, rule + 4);
            if (inputCount <= 1 || context.Matches(matcher.Kind, matcher.Data, first, firstValue))
            {
                bool secondMatches = !hasSecond || inputCount <= 2 ||
                    context.Matches(matcher.Kind, matcher.Data, second, OpenType.U16(data, rule + 6));
                if (secondMatches && RuleApply(ref context, rule, matcher))
                {
                    return true;
                }
            }
            else
            {
                for (; i + 1 < ruleCount; i++)
                {
                    int nextRule = OpenType.Offset16(data, ruleSet, ruleSet + 2 + ((i + 1) * 2));
                    if (OpenType.U16(data, nextRule) <= 1 || OpenType.U16(data, nextRule + 4) != firstValue)
                    {
                        break;
                    }
                }
            }
        }

        return false;
    }

    private static bool RuleSetApplyAll(ref ApplyContext context, int ruleSet, int ruleCount, Matcher matcher,
        bool onlySingles)
    {
        for (int i = 0; i < ruleCount; i++)
        {
            int rule = OpenType.Offset16(context.Data, ruleSet, ruleSet + 2 + (i * 2));
            if (onlySingles && OpenType.U16(context.Data, rule) > 1)
            {
                continue;
            }

            if (RuleApply(ref context, rule, matcher))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>ChainRuleSet::apply, as <see cref="RuleSetApply"/> for chained rules.</summary>
    public static bool ChainRuleSetApply(ref ApplyContext context, int ruleSet, Matcher backtrack, Matcher input,
        Matcher lookahead)
    {
        ReadOnlySpan<byte> data = context.Data;
        int ruleCount = OpenType.U16(data, ruleSet);
        if (ruleCount <= 4)
        {
            return ChainRuleSetApplyAll(ref context, ruleSet, ruleCount, backtrack, input, lookahead, false);
        }

        ShapingBuffer buffer = context.Buffer;
        context.Context.Reset(ref context, buffer.Index);
        context.Context.SetMatch(MatchKind.Always, 0, -1);
        if (!context.Context.Next(ref context, out _))
        {
            return ChainRuleSetApplyAll(ref context, ruleSet, ruleCount, backtrack, input, lookahead, true);
        }

        if (context.Context.MaySkip(ref context, buffer.Info[context.Context.Index]) != SkippingIterator.SkipNo)
        {
            return ChainRuleSetApplyAll(ref context, ruleSet, ruleCount, backtrack, input, lookahead, false);
        }

        uint first = buffer.Info[context.Context.Index].Codepoint;
        bool hasSecond = context.Context.Next(ref context, out _);
        if (hasSecond &&
            context.Context.MaySkip(ref context, buffer.Info[context.Context.Index]) != SkippingIterator.SkipNo)
        {
            return ChainRuleSetApplyAll(ref context, ruleSet, ruleCount, backtrack, input, lookahead, false);
        }

        uint second = hasSecond ? buffer.Info[context.Context.Index].Codepoint : 0;
        for (int i = 0; i < ruleCount; i++)
        {
            int at = OpenType.Offset16(data, ruleSet, ruleSet + 2 + (i * 2));
            ChainRule rule = ChainRule.Read(data, at);
            int inputLengthPlusOne = OpenType.U16(data, rule.Input - 2);
            bool firstMatches = inputLengthPlusOne > 1
                ? context.Matches(input.Kind, input.Data, first, OpenType.U16(data, rule.Input))
                : rule.LookaheadCount == 0 ||
                    context.Matches(lookahead.Kind, lookahead.Data, first, OpenType.U16(data, rule.Lookahead));
            if (firstMatches)
            {
                int length = Math.Max(inputLengthPlusOne, 1);
                bool secondMatches = !hasSecond || (length > 2
                    ? context.Matches(input.Kind, input.Data, second, OpenType.U16(data, rule.Input + 2))
                    : rule.LookaheadCount <= 2 - length || context.Matches(lookahead.Kind, lookahead.Data, second,
                        OpenType.U16(data, rule.Lookahead + ((2 - length) * 2))));
                if (secondMatches && ChainContextApply(ref context, rule, backtrack, input, lookahead))
                {
                    return true;
                }
            }
            else if (inputLengthPlusOne > 1)
            {
                uint firstValue = OpenType.U16(data, rule.Input);
                for (; i + 1 < ruleCount; i++)
                {
                    int nextAt = OpenType.Offset16(data, ruleSet, ruleSet + 2 + ((i + 1) * 2));
                    ChainRule nextRule = ChainRule.Read(data, nextAt);
                    if (OpenType.U16(data, nextRule.Input - 2) <= 1 || OpenType.U16(data, nextRule.Input) != firstValue)
                    {
                        break;
                    }
                }
            }
        }

        return false;
    }

    private static bool ChainRuleSetApplyAll(ref ApplyContext context, int ruleSet, int ruleCount, Matcher backtrack,
        Matcher input, Matcher lookahead, bool onlySingles)
    {
        for (int i = 0; i < ruleCount; i++)
        {
            int at = OpenType.Offset16(context.Data, ruleSet, ruleSet + 2 + (i * 2));
            ChainRule rule = ChainRule.Read(context.Data, at);
            if (onlySingles && (OpenType.U16(context.Data, rule.Input - 2) > 1 || rule.LookaheadCount != 0))
            {
                continue;
            }

            if (ChainContextApply(ref context, rule, backtrack, input, lookahead))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The offset at <paramref name="index"/> of a 16-bit offset array, null past its count.</summary>
    public static int OffsetAt(ReadOnlySpan<byte> data, int origin, int countField, int index)
    {
        if ((uint)index >= OpenType.U16(data, countField))
        {
            return OpenType.Null;
        }

        return OpenType.Offset16(data, origin, countField + 2 + (index * 2));
    }
}

/// <summary>Where the parts of a chained rule are: its backtrack, input, lookahead and lookup records.</summary>
/// <summary>
/// A ChainContextFormat3 subtable read once, with its lookup: its rule, the input's first coverage counted, and its
/// coverages in order, backtrack, input and lookahead, so that <see cref="ChainRule"/>'s arrays are places in them.
/// </summary>
internal sealed class ChainCoverages(ChainRule rule, CoverageTable[] coverages, GlyphDigest[] digests)
{
    // The most coverages read ahead: a rule matches at most this many glyphs on each side and its input.
    private const int MostCoverages = ApplyContext.MaxContextLength * 3;

    public ChainRule Rule { get; } = rule;

    public CoverageTable[] Coverages { get; } = coverages;

    /// <summary>The glyphs each coverage may hold, to pass over a glyph it doesn't without searching.</summary>
    public GlyphDigest[] Digests { get; } = digests;

    /// <summary>Whether coverage <paramref name="index"/> covers <paramref name="glyph"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Covers(ReadOnlySpan<byte> data, int index, uint glyph)
    {
        return Digests[index].MayHave(glyph) && Coverages[index].Index(data, glyph) != OpenType.NotCovered;
    }

    /// <summary>The subtable at <paramref name="subtable"/> read; null where it has more coverages than fit.</summary>
    public static ChainCoverages? Read(ReadOnlySpan<byte> data, int subtable)
    {
        ChainRule inFont = ChainRule.ReadCoverages(data, subtable);
        int backtrackCount = inFont.BacktrackCount;
        int inputCount = inFont.InputCount;
        int total = backtrackCount + inputCount + inFont.LookaheadCount;
        if (total > MostCoverages)
        {
            return null;
        }

        int[] tables = new int[total];
        for (int i = 0; i < backtrackCount; i++)
        {
            tables[i] = OpenType.Offset16(data, subtable, inFont.Backtrack + (i * 2));
        }

        for (int i = 0; i < inputCount; i++)
        {
            tables[backtrackCount + i] = OpenType.Offset16(data, subtable, inFont.Input - 2 + (i * 2));
        }

        int lookahead = backtrackCount + inputCount;
        for (int i = 0; i < inFont.LookaheadCount; i++)
        {
            tables[lookahead + i] = OpenType.Offset16(data, subtable, inFont.Lookahead + (i * 2));
        }

        var coverages = new CoverageTable[total];
        var digests = new GlyphDigest[total];
        for (int i = 0; i < total; i++)
        {
            coverages[i] = CoverageTable.Read(data, tables[i]);
            if (tables[i] != OpenType.Null)
            {
                OpenType.AddCoverage(data, tables[i], ref digests[i]);
            }
        }

        var rule = new ChainRule(backtrackCount, 0, inputCount, backtrackCount + 1, inFont.LookaheadCount, lookahead,
            inFont.LookupCount, inFont.Records);
        return new ChainCoverages(rule, coverages, digests);
    }
}

internal readonly struct ChainRule(
    int backtrackCount, int backtrack, int inputCount, int input, int lookaheadCount, int lookahead, int lookupCount,
    int records)
{
    public readonly int BacktrackCount = backtrackCount;
    public readonly int Backtrack = backtrack;
    public readonly int InputCount = inputCount;
    public readonly int Input = input;
    public readonly int LookaheadCount = lookaheadCount;
    public readonly int Lookahead = lookahead;
    public readonly int LookupCount = lookupCount;
    public readonly int Records = records;

    /// <summary>A ChainRule of glyph ids or classes: each array after the one before, the input one short.</summary>
    public static ChainRule Read(ReadOnlySpan<byte> data, int at)
    {
        int backtrackCount = OpenType.U16(data, at);
        int inputField = at + 2 + (backtrackCount * 2);
        int inputCount = OpenType.U16(data, inputField);
        int lookaheadField = inputField + 2 + (Math.Max(inputCount - 1, 0) * 2);
        int lookaheadCount = OpenType.U16(data, lookaheadField);
        int lookupField = lookaheadField + 2 + (lookaheadCount * 2);
        return new ChainRule(backtrackCount, at + 2, inputCount, inputField + 2, lookaheadCount, lookaheadField + 2,
            OpenType.U16(data, lookupField), lookupField + 2);
    }

    /// <summary>ChainContextFormat3: arrays of coverage offsets, the input's first one counted in it.</summary>
    public static ChainRule ReadCoverages(ReadOnlySpan<byte> data, int at)
    {
        int backtrackCount = OpenType.U16(data, at + 2);
        int inputField = at + 4 + (backtrackCount * 2);
        int inputCount = OpenType.U16(data, inputField);
        int lookaheadField = inputField + 2 + (inputCount * 2);
        int lookaheadCount = OpenType.U16(data, lookaheadField);
        int lookupField = lookaheadField + 2 + (lookaheadCount * 2);
        return new ChainRule(backtrackCount, at + 4, inputCount, inputField + 4, lookaheadCount, lookaheadField + 2,
            OpenType.U16(data, lookupField), lookupField + 2);
    }
}
