using CushtyUI.Text.Fonts.Tables;
namespace CushtyUI.Text.Fonts;

/// <summary>
/// Whether a font's rules make anything of two glyphs side by side but a kerned pair: a ligature, a glyph that
/// changes by its neighbours, an attachment. A rule that reads more than one glyph needs two of them next to each
/// other, so a text none of whose neighbours could start one is its glyphs one by one, each pair kerned as it is on
/// its own, however long the text is. It errs towards yes: a rule that would need a third glyph too counts.
/// </summary>
internal static class JoinRules
{
    /// <summary>No glyph: what a glyph asked about alone has beside it.</summary>
    public const uint NoGlyph = uint.MaxValue;

    /// <summary>
    /// Whether a rule could join <paramref name="first"/> and <paramref name="second"/>, which are left as the glyphs
    /// the font's single substitutions make of them. With <see cref="NoGlyph"/> second, whether a rule does more to
    /// the first alone than such a substitution or a placement of its own.
    /// </summary>
    public static bool MayJoin(ShapePlan plan, ShapingFont font, ref uint first, ref uint second)
    {
        bool readsOnlyPairs = plan.WantedShaper == ShaperKind.Default && !plan.ApplyMorx && !plan.ApplyKerx
            && !(plan.ApplyKern && (font.Kerning.HasStateMachine || font.Kerning.HasCrossStream));
        if (!readsOnlyPairs || IsMark(font, first) || IsMark(font, second))
        {
            return true;
        }

        return MayJoin(plan, font, 0, ref first, ref second)
            || (plan.ApplyGpos && MayJoin(plan, font, 1, ref first, ref second));
    }

    private static bool IsMark(ShapingFont font, uint glyph) => glyph != NoGlyph
        && font.Definitions.HasGlyphClasses && (font.Definitions.GlyphProps(glyph) & GlyphProperties.Mark) != 0;

    private static bool MayJoin(ShapePlan plan, ShapingFont font, int tableIndex, ref uint first, ref uint second)
    {
        LayoutTable table = tableIndex == 0 ? font.Substitution : font.Positioning;
        ReadOnlySpan<byte> data = table.Data;
        foreach (ShapePlan.LookupMap entry in plan.Lookups(tableIndex))
        {
            bool applies = (entry.Mask & plan.GlobalMask) != 0;
            if (!applies || table.Lookup(data, entry.Index) is not { } lookup
                || !(lookup.Digest.MayHave(first) || lookup.Digest.MayHave(second)))
            {
                continue;
            }

            if (MayJoin(data, lookup, tableIndex == 1, first, second))
            {
                return true;
            }

            if (tableIndex == 0)
            {
                first = Substituted(data, lookup, first);
                second = Substituted(data, lookup, second);
                if (IsMark(font, first) || IsMark(font, second))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool MayJoin(ReadOnlySpan<byte> data, LayoutLookup lookup, bool positions, uint first, uint second)
    {
        // A lookup that passes over letters could reach past the second one.
        const int PassesOverLetters = LookupFlags.IgnoreBaseGlyphs | LookupFlags.IgnoreLigatures;
        bool passesOver = (lookup.Props & PassesOverLetters) != 0;
        foreach (LookupSubtable subtable in lookup.Subtables)
        {
            int index = Covers(data, subtable, first);
            bool covers = index != OpenType.NotCovered;
            int at = subtable.Offset;
            bool joins = (positions, subtable.Type) switch
            {
                (_, 0) or (_, 1) => false,
                (true, 2) => covers && (passesOver || OpenType.U16(data, at + 6) != 0), // it moves the second too
                (false, 4) => covers && (passesOver || LigatureMayJoin(data, at, index, second)),
                (false, 5) or (true, 7) => covers && (passesOver || ContextMayJoin(data, at, index, first, second)),
                (false, 6) or (true, 8) => (covers && passesOver)
                    || ChainMayJoin(data, subtable, index, first, second),
                _ => covers,
            };
            if (joins)
            {
                return true;
            }
        }

        return false;
    }

    private static int Covers(ReadOnlySpan<byte> data, in LookupSubtable subtable, uint glyph) =>
        glyph != NoGlyph && subtable.Digest.MayHave(glyph) ? subtable.Coverage.Index(data, glyph) : OpenType.NotCovered;

    // What a lookup of single substitutions makes of a glyph: what the first subtable that covers it says.
    private static uint Substituted(ReadOnlySpan<byte> data, LayoutLookup lookup, uint glyph)
    {
        foreach (LookupSubtable subtable in lookup.Subtables)
        {
            int index = subtable.Type == 1 ? Covers(data, subtable, glyph) : OpenType.NotCovered;
            if (index != OpenType.NotCovered
                && SubstitutionLookups.TrySubstitute(data, subtable.Offset, index, glyph, out uint substitute))
            {
                return substitute;
            }
        }

        return glyph;
    }

    private static bool LigatureMayJoin(ReadOnlySpan<byte> data, int subtable, int index, uint second)
    {
        int set = LayoutApply.OffsetAt(data, subtable, subtable + 4, index);
        int count = OpenType.U16(data, set);
        for (int i = 0; i < count; i++)
        {
            int ligature = OpenType.Offset16(data, set, set + 2 + (i * 2));
            if (OpenType.U16(data, ligature + 2) <= 1 || OpenType.U16(data, ligature + 4) == second)
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContextMayJoin(ReadOnlySpan<byte> data, int subtable, int index, uint first, uint second)
    {
        switch (OpenType.U16(data, subtable))
        {
            case 1:
                {
                    int rules = LayoutApply.OffsetAt(data, subtable, subtable + 4, index);
                    return RulesMayJoin(data, rules, new Matcher(MatchKind.Glyph, 0), second);
                }

            case 2:
                {
                    int classes = OpenType.Offset16(data, subtable, subtable + 4);
                    int firstClass = OpenType.Class(data, classes, first);
                    int rules = LayoutApply.OffsetAt(data, subtable, subtable + 6, firstClass);
                    return RulesMayJoin(data, rules, new Matcher(MatchKind.Class, classes), second);
                }

            default:
                return OpenType.U16(data, subtable + 2) <= 1
                    || Matches(data, new Matcher(MatchKind.Coverage, subtable), subtable + 8, second);
        }
    }

    private static bool RulesMayJoin(ReadOnlySpan<byte> data, int rules, Matcher matcher, uint second)
    {
        int count = OpenType.U16(data, rules);
        for (int i = 0; i < count; i++)
        {
            int rule = OpenType.Offset16(data, rules, rules + 2 + (i * 2));
            if (OpenType.U16(data, rule) <= 1 || Matches(data, matcher, rule + 4, second))
            {
                return true;
            }
        }

        return false;
    }

    // A chained rule is met at its input's first glyph and the one after, or, where its input is one glyph with
    // nothing asked of what follows, at that glyph and the one before.
    private static bool ChainMayJoin(ReadOnlySpan<byte> data, in LookupSubtable subtable, int index, uint first,
        uint second)
    {
        int at = subtable.Offset;
        int secondIndex = Covers(data, subtable, second);
        if (index == OpenType.NotCovered && secondIndex == OpenType.NotCovered)
        {
            return false;
        }

        switch (OpenType.U16(data, at))
        {
            case 1:
                {
                    var glyphs = new Matcher(MatchKind.Glyph, 0);
                    return ChainRulesMayJoin(data, RuleSet(data, at, at + 4, index), glyphs, glyphs, second)
                        || ChainRulesMayFollow(data, RuleSet(data, at, at + 4, secondIndex), glyphs, first);
                }

            case 2:
                {
                    var before = new Matcher(MatchKind.Class, OpenType.Offset16(data, at, at + 4));
                    int classes = OpenType.Offset16(data, at, at + 6);
                    var after = new Matcher(MatchKind.Class, OpenType.Offset16(data, at, at + 8));
                    int rules = index == OpenType.NotCovered ? index : OpenType.Class(data, classes, first);
                    int following = secondIndex == OpenType.NotCovered
                        ? secondIndex
                        : OpenType.Class(data, classes, second);
                    return ChainRulesMayJoin(data, RuleSet(data, at, at + 10, rules),
                            new Matcher(MatchKind.Class, classes), after, second)
                        || ChainRulesMayFollow(data, RuleSet(data, at, at + 10, following), before, first);
                }

            default:
                {
                    ChainRule rule = ChainRule.ReadCoverages(data, at);
                    var coverages = new Matcher(MatchKind.Coverage, at);
                    return (index != OpenType.NotCovered && MayJoin(data, rule, coverages, coverages, second))
                        || (secondIndex != OpenType.NotCovered && MayFollow(data, rule, coverages, first));
                }
        }
    }

    private static int RuleSet(ReadOnlySpan<byte> data, int subtable, int countField, int index) =>
        index == OpenType.NotCovered ? OpenType.Null : LayoutApply.OffsetAt(data, subtable, countField, index);

    private static bool ChainRulesMayJoin(ReadOnlySpan<byte> data, int rules, Matcher input, Matcher after,
        uint second)
    {
        int count = OpenType.U16(data, rules);
        for (int i = 0; i < count; i++)
        {
            ChainRule rule = ChainRule.Read(data, OpenType.Offset16(data, rules, rules + 2 + (i * 2)));
            if (MayJoin(data, rule, input, after, second))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ChainRulesMayFollow(ReadOnlySpan<byte> data, int rules, Matcher before, uint first)
    {
        int count = OpenType.U16(data, rules);
        for (int i = 0; i < count; i++)
        {
            ChainRule rule = ChainRule.Read(data, OpenType.Offset16(data, rules, rules + 2 + (i * 2)));
            if (MayFollow(data, rule, before, first))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MayJoin(ReadOnlySpan<byte> data, in ChainRule rule, Matcher input, Matcher after, uint second)
    {
        if (rule.InputCount > 1)
        {
            return Matches(data, input, rule.Input, second);
        }

        return rule.LookaheadCount > 0 ? Matches(data, after, rule.Lookahead, second) : rule.BacktrackCount == 0;
    }

    private static bool MayFollow(ReadOnlySpan<byte> data, in ChainRule rule, Matcher before, uint first) =>
        rule.InputCount <= 1 && rule.LookaheadCount == 0
        && (rule.BacktrackCount == 0 || Matches(data, before, rule.Backtrack, first));

    private static bool Matches(ReadOnlySpan<byte> data, Matcher matcher, int valueAt, uint glyph) =>
        glyph != NoGlyph && matcher.Matches(data, glyph, OpenType.U16(data, valueAt));
}
