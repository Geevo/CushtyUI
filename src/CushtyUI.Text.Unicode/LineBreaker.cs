namespace CushtyUI.Text.Unicode;

/// <summary>
/// The Unicode line breaking algorithm (UAX #14, rules LB1 to LB31 as Unicode 17.0.0 has them, untailored),
/// written from the standard: where a line may end, and where it must. A breaker keeps its buffers, so finding
/// breaks allocates only when a text is longer than any before it; it is not for two threads at once.
/// </summary>
public sealed class LineBreaker
{
    private const ulong Quotations =
        1UL << (int)LineBreakClass.Quotation | 1UL << (int)LineBreakClass.QuotationInitial |
        1UL << (int)LineBreakClass.QuotationFinal;
    private const ulong Letters = 1UL << (int)LineBreakClass.Alphabetic | 1UL << (int)LineBreakClass.HebrewLetter;
    private const ulong Hyphens = 1UL << (int)LineBreakClass.Hyphen | 1UL << (int)LineBreakClass.UnambiguousHyphen;
    private const ulong HangulClasses =
        1UL << (int)LineBreakClass.JL | 1UL << (int)LineBreakClass.JV | 1UL << (int)LineBreakClass.JT |
        1UL << (int)LineBreakClass.H2 | 1UL << (int)LineBreakClass.H3;
    private const ulong HardBreaks =
        1UL << (int)LineBreakClass.MandatoryBreak | 1UL << (int)LineBreakClass.CarriageReturn |
        1UL << (int)LineBreakClass.LineFeed | 1UL << (int)LineBreakClass.NextLine;

    /// <summary>The line must end after this character (a line feed, the text's end).</summary>
    public const byte Mandatory = 0;

    /// <summary>The line may end after this character.</summary>
    public const byte Allowed = 1;

    /// <summary>The line may not end after this character.</summary>
    public const byte Prohibited = 2;

    /// <summary>The first half of a surrogate pair: the answer is on the second.</summary>
    public const byte InsideCharacter = 3;

    // Stands for the start or the end of the text where a rule asks what is next to a character.
    private const LineBreakClass NoCharacter = (LineBreakClass)0xFF;

    // Units either side of the text that the rules may look at.
    private const int Margin = 2;

    private const uint DottedCircle = 0x25CC;
    private const byte EndsInJoiner = 0x01;
    private const byte IsDottedCircle = 0x02;

    private uint[] _codePoints = [];
    private byte[] _codePointBreaks = [];

    // A unit is a character with the combining marks and joiners after it, which rule LB9 has take its class.
    private LineBreakClass[] _unitClasses = [];
    private int[] _unitEnds = [];
    private byte[] _unitData = [];
    private byte[] _unitFlags = [];
    private int _unitCount;

    /// <summary>
    /// Writes, for each UTF-16 code unit of <paramref name="text"/>, whether a line may end after it:
    /// <see cref="Mandatory"/>, <see cref="Allowed"/>, <see cref="Prohibited"/> or <see cref="InsideCharacter"/>.
    /// The last is always <see cref="Mandatory"/> (rule LB3).
    /// </summary>
    public void FindBreaks(ReadOnlySpan<char> text, Span<byte> breaks)
    {
        if (breaks.Length < text.Length)
        {
            throw new ArgumentException("Needs a byte for each character of the text.", nameof(breaks));
        }

        Reserve(text.Length);
        int count = 0;
        for (int index = 0; index < text.Length; index++)
        {
            uint codePoint = text[index];
            bool pair = char.IsHighSurrogate(text[index]) && index + 1 < text.Length
                && char.IsLowSurrogate(text[index + 1]);
            if (pair)
            {
                codePoint = (uint)char.ConvertToUtf32(text[index], text[index + 1]);
                index++;
            }

            _codePoints[count++] = codePoint;
        }

        Resolve(_codePoints.AsSpan(0, count), _codePointBreaks.AsSpan(0, count));

        int unit = 0;
        for (int index = 0; index < count; index++)
        {
            if (_codePoints[index] > char.MaxValue)
            {
                breaks[unit++] = InsideCharacter;
            }

            breaks[unit++] = _codePointBreaks[index];
        }
    }

    /// <summary>The same for code points: one answer each, never <see cref="InsideCharacter"/>.</summary>
    public void FindBreaks(ReadOnlySpan<uint> codePoints, Span<byte> breaks)
    {
        if (breaks.Length < codePoints.Length)
        {
            throw new ArgumentException("Needs a byte for each code point of the text.", nameof(breaks));
        }

        Reserve(codePoints.Length);
        Resolve(codePoints, breaks[..codePoints.Length]);
    }

    private void Reserve(int length)
    {
        if (_codePoints.Length >= length)
        {
            return;
        }

        int size = Math.Max(length, _codePoints.Length * 2);
        _codePoints = new uint[size];
        _codePointBreaks = new byte[size];
        _unitClasses = new LineBreakClass[Margin + size + Margin];
        _unitClasses.AsSpan(0, Margin).Fill(NoCharacter);
        _unitEnds = new int[size];
        _unitData = new byte[Margin + size + Margin];
        _unitFlags = new byte[Margin + size + Margin];
    }

    private void Resolve(ReadOnlySpan<uint> codePoints, Span<byte> breaks)
    {
        if (codePoints.IsEmpty)
        {
            return;
        }

        GatherUnits(codePoints);
        breaks.Fill(Prohibited);

        // What the rules that look back over more than one character need, kept up as the units go by.
        int beforeSpaces = -1;
        int regionalIndicators = 0;
        NumberState number = NumberState.None;
        for (int unit = 0; unit < _unitCount; unit++)
        {
            LineBreakClass current = ClassAt(unit);
            if (current != LineBreakClass.Space)
            {
                beforeSpaces = unit;
            }

            regionalIndicators = current == LineBreakClass.RegionalIndicator ? regionalIndicators + 1 : 0;
            number = NextNumberState(number, current);

            bool last = unit == _unitCount - 1;
            breaks[_unitEnds[unit]] = last ? Mandatory : Decide(unit, beforeSpaces, regionalIndicators, number);
        }
    }

    // LB9 and LB10: a mark or joiner takes the class of the character it follows, and is Alphabetic where it
    // follows none it can join.
    private void GatherUnits(ReadOnlySpan<uint> codePoints)
    {
        _unitCount = 0;
        bool canExtend = false;
        for (int index = 0; index < codePoints.Length; index++)
        {
            byte data = UnicodeTables.LineBreakData(codePoints[index]);
            var lineClass = (LineBreakClass)(data & UnicodeTables.LineBreakClassMask);
            bool joiner = lineClass == LineBreakClass.ZWJ;
            bool attaches = joiner || lineClass == LineBreakClass.CombiningMark;
            if (attaches && canExtend)
            {
                int unit = Margin + _unitCount - 1;
                _unitEnds[unit - Margin] = index;
                _unitFlags[unit] = (byte)(joiner ? _unitFlags[unit] | EndsInJoiner : _unitFlags[unit] & ~EndsInJoiner);
                continue;
            }

            byte flags = 0;
            if (attaches)
            {
                // LB10: on its own it is an Alphabetic of no East Asian width.
                lineClass = LineBreakClass.Alphabetic;
                data = 0;
                flags = joiner ? EndsInJoiner : (byte)0;
            }
            else if (codePoints[index] == DottedCircle)
            {
                flags = IsDottedCircle;
            }

            _unitClasses[Margin + _unitCount] = lineClass;
            _unitEnds[_unitCount] = index;
            _unitData[Margin + _unitCount] = data;
            _unitFlags[Margin + _unitCount] = flags;
            _unitCount++;
            canExtend = lineClass is not (LineBreakClass.MandatoryBreak or LineBreakClass.CarriageReturn
                or LineBreakClass.LineFeed or LineBreakClass.NextLine or LineBreakClass.Space
                or LineBreakClass.ZWSpace);
        }

        _unitClasses.AsSpan(Margin + _unitCount, Margin).Fill(NoCharacter);
        _unitData.AsSpan(Margin + _unitCount, Margin).Clear();
        _unitFlags.AsSpan(Margin + _unitCount, Margin).Clear();
    }

    // Where a unit stands in LB25's number: NU (SY | IS)* and then one CL or CP.
    private enum NumberState : byte
    {
        None,
        Digits,
        Closed,
    }

    private static NumberState NextNumberState(NumberState state, LineBreakClass current)
    {
        if (current == LineBreakClass.Numeric)
        {
            return NumberState.Digits;
        }

        if (state != NumberState.Digits)
        {
            return NumberState.None;
        }

        return current switch
        {
            LineBreakClass.BreakSymbols or LineBreakClass.InfixNumeric => NumberState.Digits,
            LineBreakClass.ClosePunctuation or LineBreakClass.CloseParenthesis => NumberState.Closed,
            _ => NumberState.None,
        };
    }

    // A unit's class, data and flags. The rules look up to two units either side of the text, which the margins
    // answer with no character, no data and no flags, so a read needs no range check and is small enough to inline.
    private LineBreakClass ClassAt(int unit)
    {
        return _unitClasses[Margin + unit];
    }

    private byte DataAt(int unit)
    {
        return _unitData[Margin + unit];
    }

    private byte FlagsAt(int unit)
    {
        return _unitFlags[Margin + unit];
    }

    private bool EastAsian(int unit)
    {
        return (DataAt(unit) & UnicodeTables.LineBreakEastAsian) != 0;
    }

    private bool DottedCircleAt(int unit)
    {
        return (FlagsAt(unit) & IsDottedCircle) != 0;
    }

    // LB28a's (AK | ◌ | AS).
    private bool AksaraAt(int unit)
    {
        return ClassAt(unit) is LineBreakClass.Aksara or LineBreakClass.AksaraStart || DottedCircleAt(unit);
    }

    private static bool IsQuotation(LineBreakClass lineClass)
    {
        return ClassSet.Has(Quotations, (int)lineClass);
    }

    private static bool IsLetter(LineBreakClass lineClass)
    {
        return ClassSet.Has(Letters, (int)lineClass);
    }

    private static bool IsHyphen(LineBreakClass lineClass)
    {
        return ClassSet.Has(Hyphens, (int)lineClass);
    }

    private static bool IsHangul(LineBreakClass lineClass)
    {
        return ClassSet.Has(HangulClasses, (int)lineClass);
    }

    private static bool IsHardBreak(LineBreakClass lineClass)
    {
        return ClassSet.Has(HardBreaks, (int)lineClass);
    }

    // The break between a unit and the next, by the first rule that says.
    private byte Decide(int unit, int beforeSpaces, int regionalIndicators, NumberState number)
    {
        LineBreakClass before = ClassAt(unit);
        LineBreakClass after = ClassAt(unit + 1);
        LineBreakClass afterNext = ClassAt(unit + 2);
        LineBreakClass previous = ClassAt(unit - 1);

        // Two letters, the most common pair, get LB28's answer at once: no rule before it allows a break between
        // them (LB8a, the only one that could say, prohibits too).
        if (IsLetter(before) && IsLetter(after))
        {
            return Prohibited;
        }

        // Two ideographs, most of a Chinese or Japanese text, get LB31's answer: of the rules before it only LB8a,
        // a joiner between them, can say otherwise.
        if (before == LineBreakClass.Ideographic && after == LineBreakClass.Ideographic)
        {
            return (FlagsAt(unit) & EndsInJoiner) != 0 ? Prohibited : Allowed;
        }

        // LB4 and LB5: hard breaks.
        if (before == LineBreakClass.MandatoryBreak)
        {
            return Mandatory;
        }

        if (before == LineBreakClass.CarriageReturn && after == LineBreakClass.LineFeed)
        {
            return Prohibited;
        }

        if (IsHardBreak(before))
        {
            return Mandatory;
        }

        // LB6 and LB7.
        if (IsHardBreak(after) || after is LineBreakClass.Space or LineBreakClass.ZWSpace)
        {
            return Prohibited;
        }

        // LB8: after a zero width space and any spaces.
        LineBreakClass spaced = ClassAt(beforeSpaces);
        if (spaced == LineBreakClass.ZWSpace)
        {
            return Allowed;
        }

        // LB8a: not after a zero width joiner.
        if ((FlagsAt(unit) & EndsInJoiner) != 0)
        {
            return Prohibited;
        }

        // LB11 and LB12.
        if (before == LineBreakClass.WordJoiner || after == LineBreakClass.WordJoiner || before == LineBreakClass.Glue)
        {
            return Prohibited;
        }

        // LB12a.
        bool mayBreakBeforeGlue = before == LineBreakClass.Space || before == LineBreakClass.BreakAfter
            || IsHyphen(before);
        if (after == LineBreakClass.Glue && !mayBreakBeforeGlue)
        {
            return Prohibited;
        }

        // LB13.
        if (after is LineBreakClass.ClosePunctuation or LineBreakClass.CloseParenthesis
            or LineBreakClass.Exclamation or LineBreakClass.BreakSymbols)
        {
            return Prohibited;
        }

        // LB14.
        if (spaced == LineBreakClass.OpenPunctuation)
        {
            return Prohibited;
        }

        // LB15a: after an initial quotation mark that opens, and any spaces.
        if (spaced == LineBreakClass.QuotationInitial)
        {
            LineBreakClass beforeQuotation = ClassAt(beforeSpaces - 1);
            bool opens = beforeQuotation == NoCharacter || IsHardBreak(beforeQuotation)
                || IsQuotation(beforeQuotation)
                || beforeQuotation is LineBreakClass.OpenPunctuation or LineBreakClass.Glue or LineBreakClass.Space
                    or LineBreakClass.ZWSpace;
            if (opens)
            {
                return Prohibited;
            }
        }

        // LB15b: before a final quotation mark that closes.
        if (after == LineBreakClass.QuotationFinal)
        {
            bool closes = afterNext == NoCharacter || IsHardBreak(afterNext) || IsQuotation(afterNext)
                || afterNext is LineBreakClass.Space or LineBreakClass.Glue or LineBreakClass.WordJoiner
                    or LineBreakClass.ClosePunctuation or LineBreakClass.CloseParenthesis
                    or LineBreakClass.Exclamation or LineBreakClass.InfixNumeric or LineBreakClass.BreakSymbols
                    or LineBreakClass.ZWSpace;
            if (closes)
            {
                return Prohibited;
            }
        }

        // LB15c and LB15d.
        if (after == LineBreakClass.InfixNumeric)
        {
            bool beforeDecimal = before == LineBreakClass.Space && afterNext == LineBreakClass.Numeric;
            return beforeDecimal ? Allowed : Prohibited;
        }

        // LB16 and LB17.
        bool closedBefore = spaced is LineBreakClass.ClosePunctuation or LineBreakClass.CloseParenthesis;
        if (closedBefore && after == LineBreakClass.Nonstarter)
        {
            return Prohibited;
        }

        if (spaced == LineBreakClass.BreakBoth && after == LineBreakClass.BreakBoth)
        {
            return Prohibited;
        }

        // LB18.
        if (before == LineBreakClass.Space)
        {
            return Allowed;
        }

        // LB19: not before a quotation mark that isn't initial, nor after one that isn't final.
        if (after is LineBreakClass.Quotation or LineBreakClass.QuotationFinal
            || before is LineBreakClass.Quotation or LineBreakClass.QuotationInitial)
        {
            return Prohibited;
        }

        // LB19a: nor around any quotation mark, unless East Asian characters are on both sides of it.
        if (IsQuotation(after))
        {
            bool eastAsianAfter = unit + 2 < _unitCount && EastAsian(unit + 2);
            if (!EastAsian(unit) || !eastAsianAfter)
            {
                return Prohibited;
            }
        }

        if (IsQuotation(before))
        {
            bool eastAsianBefore = unit > 0 && EastAsian(unit - 1);
            if (!EastAsian(unit + 1) || !eastAsianBefore)
            {
                return Prohibited;
            }
        }

        // LB20.
        if (before == LineBreakClass.ContingentBreak || after == LineBreakClass.ContingentBreak)
        {
            return Allowed;
        }

        // LB20a: not after a hyphen that starts a word.
        if (IsHyphen(before) && IsLetter(after))
        {
            bool startsAWord = previous == NoCharacter || IsHardBreak(previous)
                || previous is LineBreakClass.Space or LineBreakClass.ZWSpace or LineBreakClass.ContingentBreak
                    or LineBreakClass.Glue;
            if (startsAWord)
            {
                return Prohibited;
            }
        }

        // LB21.
        if (after == LineBreakClass.BreakAfter || IsHyphen(after) || after == LineBreakClass.Nonstarter
            || before == LineBreakClass.BreakBefore)
        {
            return Prohibited;
        }

        // LB21a and LB21b.
        if (previous == LineBreakClass.HebrewLetter && IsHyphen(before) && after != LineBreakClass.HebrewLetter)
        {
            return Prohibited;
        }

        if (before == LineBreakClass.BreakSymbols && after == LineBreakClass.HebrewLetter)
        {
            return Prohibited;
        }

        // LB22.
        if (after == LineBreakClass.Inseparable)
        {
            return Prohibited;
        }

        // LB23.
        bool letterThenDigit = IsLetter(before) && after == LineBreakClass.Numeric;
        bool digitThenLetter = before == LineBreakClass.Numeric && IsLetter(after);
        if (letterThenDigit || digitThenLetter)
        {
            return Prohibited;
        }

        // LB23a.
        bool ideographBefore = before is LineBreakClass.Ideographic or LineBreakClass.EBase or LineBreakClass.EModifier;
        bool ideographAfter = after is LineBreakClass.Ideographic or LineBreakClass.EBase or LineBreakClass.EModifier;
        if ((before == LineBreakClass.PrefixNumeric && ideographAfter)
            || (ideographBefore && after == LineBreakClass.PostfixNumeric))
        {
            return Prohibited;
        }

        // LB24.
        bool affixBefore = before is LineBreakClass.PrefixNumeric or LineBreakClass.PostfixNumeric;
        bool affixAfter = after is LineBreakClass.PrefixNumeric or LineBreakClass.PostfixNumeric;
        if ((affixBefore && IsLetter(after)) || (IsLetter(before) && affixAfter))
        {
            return Prohibited;
        }

        // LB25: numbers with their signs, separators and brackets stay whole.
        if (number != NumberState.None && affixAfter)
        {
            return Prohibited;
        }

        if (affixBefore)
        {
            bool bracketedNumber = after == LineBreakClass.OpenPunctuation
                && (afterNext == LineBreakClass.Numeric
                    || (afterNext == LineBreakClass.InfixNumeric && ClassAt(unit + 3) == LineBreakClass.Numeric));
            if (bracketedNumber || after == LineBreakClass.Numeric)
            {
                return Prohibited;
            }
        }

        if (after == LineBreakClass.Numeric)
        {
            bool joins = before is LineBreakClass.Hyphen or LineBreakClass.InfixNumeric
                || number == NumberState.Digits;
            if (joins)
            {
                return Prohibited;
            }
        }

        // LB26 and LB27: Korean syllable blocks.
        bool syllable = before switch
        {
            LineBreakClass.JL => after is LineBreakClass.JL or LineBreakClass.JV or LineBreakClass.H2
                or LineBreakClass.H3,
            LineBreakClass.JV or LineBreakClass.H2 => after is LineBreakClass.JV or LineBreakClass.JT,
            LineBreakClass.JT or LineBreakClass.H3 => after == LineBreakClass.JT,
            _ => false,
        };
        if (syllable)
        {
            return Prohibited;
        }

        if ((IsHangul(before) && after == LineBreakClass.PostfixNumeric)
            || (before == LineBreakClass.PrefixNumeric && IsHangul(after)))
        {
            return Prohibited;
        }

        // LB28.
        if (IsLetter(before) && IsLetter(after))
        {
            return Prohibited;
        }

        // LB28a: orthographic syllables of the Brahmic scripts.
        bool aksaraAfter = after == LineBreakClass.Aksara || DottedCircleAt(unit + 1);
        if (before == LineBreakClass.AksaraPrebase && (aksaraAfter || after == LineBreakClass.AksaraStart))
        {
            return Prohibited;
        }

        if (AksaraAt(unit) && after is LineBreakClass.ViramaFinal or LineBreakClass.Virama)
        {
            return Prohibited;
        }

        if (AksaraAt(unit - 1) && before == LineBreakClass.Virama && aksaraAfter)
        {
            return Prohibited;
        }

        if (AksaraAt(unit) && AksaraAt(unit + 1) && afterNext == LineBreakClass.ViramaFinal)
        {
            return Prohibited;
        }

        // LB29.
        if (before == LineBreakClass.InfixNumeric && IsLetter(after))
        {
            return Prohibited;
        }

        // LB30: brackets that aren't East Asian hold to letters and digits.
        bool wordBefore = IsLetter(before) || before == LineBreakClass.Numeric;
        bool wordAfter = IsLetter(after) || after == LineBreakClass.Numeric;
        if (wordBefore && after == LineBreakClass.OpenPunctuation && !EastAsian(unit + 1))
        {
            return Prohibited;
        }

        if (before == LineBreakClass.CloseParenthesis && !EastAsian(unit) && wordAfter)
        {
            return Prohibited;
        }

        // LB30a: between the two regional indicators of a flag.
        bool flagHalf = regionalIndicators % 2 == 1;
        if (before == LineBreakClass.RegionalIndicator && after == LineBreakClass.RegionalIndicator && flagHalf)
        {
            return Prohibited;
        }

        // LB30b.
        bool pictographBefore = before == LineBreakClass.EBase
            || (DataAt(unit) & UnicodeTables.LineBreakUnassignedPictographic) != 0;
        if (pictographBefore && after == LineBreakClass.EModifier)
        {
            return Prohibited;
        }

        // LB31.
        return Allowed;
    }
}
