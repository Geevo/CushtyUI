namespace CushtyUI.Text.Unicode;

/// <summary>
/// Unicode's default word boundaries (UAX #29, rules WB1 to WB999 as Unicode 17.0.0 has them), written from the
/// standard: <c>don't</c> and <c>3.14</c> are one word, a vowel sign stays in its word. A breaker keeps its
/// buffers, so finding boundaries allocates only when a text is longer than any before it; it is not for two
/// threads at once.
/// </summary>
public sealed class WordBreaker
{
    private const ulong LineEnds =
        1UL << (int)WordBreakClass.Newline | 1UL << (int)WordBreakClass.CR | 1UL << (int)WordBreakClass.LF;
    private const ulong Letters = 1UL << (int)WordBreakClass.ALetter | 1UL << (int)WordBreakClass.HebrewLetter;
    private const ulong LetterJoiners =
        1UL << (int)WordBreakClass.MidLetter | 1UL << (int)WordBreakClass.MidNumLet |
        1UL << (int)WordBreakClass.SingleQuote;
    private const ulong DigitJoiners =
        1UL << (int)WordBreakClass.MidNum | 1UL << (int)WordBreakClass.MidNumLet |
        1UL << (int)WordBreakClass.SingleQuote;

    /// <summary>A word boundary follows this character.</summary>
    public const byte Boundary = 1;

    /// <summary>No word boundary follows this character.</summary>
    public const byte NoBoundary = 0;

    // Stands for the start or the end of the text where a rule asks what is next to a character.
    private const WordBreakClass NoCharacter = (WordBreakClass)0xFF;

    // Units either side of the text that the rules may look at.
    private const int Margin = 2;

    private const byte EndsInJoiner = 0x01;
    private const byte Extended = 0x02;
    private const byte Pictographic = 0x04;

    private uint[] _codePoints = [];
    private byte[] _codePointBreaks = [];

    // A unit is a character with the Extend, Format and ZWJ characters after it, which rule WB4 passes over.
    private WordBreakClass[] _unitClasses = [];
    private int[] _unitEnds = [];
    private byte[] _unitFlags = [];
    private int _unitCount;

    /// <summary>
    /// Writes, for each UTF-16 code unit of <paramref name="text"/>, <see cref="Boundary"/> where a word boundary
    /// follows it and <see cref="NoBoundary"/> elsewhere, the first half of a surrogate pair included. The last is
    /// always a boundary (rule WB2).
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
                breaks[unit++] = NoBoundary;
            }

            breaks[unit++] = _codePointBreaks[index];
        }
    }

    /// <summary>The same for code points: one answer each.</summary>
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
        _unitClasses = new WordBreakClass[Margin + size + Margin];
        _unitClasses.AsSpan(0, Margin).Fill(NoCharacter);
        _unitEnds = new int[size];
        _unitFlags = new byte[Margin + size + Margin];
    }

    private void Resolve(ReadOnlySpan<uint> codePoints, Span<byte> breaks)
    {
        if (codePoints.IsEmpty)
        {
            return;
        }

        GatherUnits(codePoints);
        breaks.Fill(NoBoundary);

        int regionalIndicators = 0;
        for (int unit = 0; unit < _unitCount; unit++)
        {
            bool indicator = ClassAt(unit) == WordBreakClass.RegionalIndicator;
            regionalIndicators = indicator ? regionalIndicators + 1 : 0;
            bool last = unit == _unitCount - 1;
            bool boundary = last || IsBoundary(unit, regionalIndicators);
            breaks[_unitEnds[unit]] = boundary ? Boundary : NoBoundary;
        }
    }

    // WB4: Extend, Format and ZWJ belong to the character before them, unless that is a line end.
    private void GatherUnits(ReadOnlySpan<uint> codePoints)
    {
        _unitCount = 0;
        bool canExtend = false;
        for (int index = 0; index < codePoints.Length; index++)
        {
            byte data = UnicodeTables.WordBreakData(codePoints[index]);
            var wordClass = (WordBreakClass)(data & UnicodeTables.WordBreakClassMask);
            bool joiner = wordClass == WordBreakClass.ZWJ;
            bool attaches = joiner || wordClass is WordBreakClass.Extend or WordBreakClass.Format;
            if (attaches && canExtend)
            {
                int unit = Margin + _unitCount - 1;
                _unitEnds[unit - Margin] = index;
                int flags = (_unitFlags[unit] | Extended) & ~EndsInJoiner;
                _unitFlags[unit] = (byte)(joiner ? flags | EndsInJoiner : flags);
                continue;
            }

            int ownFlags = joiner ? EndsInJoiner : 0;
            if ((data & UnicodeTables.WordBreakPictographic) != 0)
            {
                ownFlags |= Pictographic;
            }

            _unitClasses[Margin + _unitCount] = wordClass;
            _unitEnds[_unitCount] = index;
            _unitFlags[Margin + _unitCount] = (byte)ownFlags;
            _unitCount++;
            canExtend = !IsLineEnd(wordClass);
        }

        _unitClasses.AsSpan(Margin + _unitCount, Margin).Fill(NoCharacter);
        _unitFlags.AsSpan(Margin + _unitCount, Margin).Clear();
    }

    // A unit's class and flags. The rules look one unit before the text and two past it, which the margins answer
    // with no character and no flags, so a read needs no range check and is small enough to inline.
    private WordBreakClass ClassAt(int unit)
    {
        return _unitClasses[Margin + unit];
    }

    private byte FlagsAt(int unit)
    {
        return _unitFlags[Margin + unit];
    }

    private static bool IsLineEnd(WordBreakClass wordClass)
    {
        return ClassSet.Has(LineEnds, (int)wordClass);
    }

    // AHLetter.
    private static bool IsLetter(WordBreakClass wordClass)
    {
        return ClassSet.Has(Letters, (int)wordClass);
    }

    // (MidLetter | MidNumLetQ), which holds letters together: an apostrophe, a full stop.
    private static bool JoinsLetters(WordBreakClass wordClass)
    {
        return ClassSet.Has(LetterJoiners, (int)wordClass);
    }

    // (MidNum | MidNumLetQ), which holds digits together: a comma, a full stop.
    private static bool JoinsDigits(WordBreakClass wordClass)
    {
        return ClassSet.Has(DigitJoiners, (int)wordClass);
    }

    // Whether a word boundary lies between a unit and the next, by the first rule that says.
    private bool IsBoundary(int unit, int regionalIndicators)
    {
        WordBreakClass before = ClassAt(unit);
        WordBreakClass after = ClassAt(unit + 1);
        WordBreakClass afterNext = ClassAt(unit + 2);
        WordBreakClass previous = ClassAt(unit - 1);
        byte flags = FlagsAt(unit);
        byte flagsAfter = FlagsAt(unit + 1);

        // WB3, WB3a, WB3b.
        if (before == WordBreakClass.CR && after == WordBreakClass.LF)
        {
            return false;
        }

        if (IsLineEnd(before) || IsLineEnd(after))
        {
            return true;
        }

        // WB3c: an emoji joined to the one before.
        if ((flags & EndsInJoiner) != 0 && (flagsAfter & Pictographic) != 0)
        {
            return false;
        }

        // WB3d: spaces next to each other, with nothing between.
        bool spaces = before == WordBreakClass.WSegSpace && after == WordBreakClass.WSegSpace;
        if (spaces && (flags & Extended) == 0)
        {
            return false;
        }

        // WB5 to WB7: letters, and letters round an apostrophe or a full stop.
        if (IsLetter(before) && IsLetter(after))
        {
            return false;
        }

        if (IsLetter(before) && JoinsLetters(after) && IsLetter(afterNext))
        {
            return false;
        }

        if (IsLetter(previous) && JoinsLetters(before) && IsLetter(after))
        {
            return false;
        }

        // WB7a to WB7c: Hebrew's quotation marks inside a word.
        if (before == WordBreakClass.HebrewLetter && after == WordBreakClass.SingleQuote)
        {
            return false;
        }

        bool hebrewAfterNext = afterNext == WordBreakClass.HebrewLetter;
        if (before == WordBreakClass.HebrewLetter && after == WordBreakClass.DoubleQuote && hebrewAfterNext)
        {
            return false;
        }

        bool hebrewPrevious = previous == WordBreakClass.HebrewLetter;
        if (hebrewPrevious && before == WordBreakClass.DoubleQuote && after == WordBreakClass.HebrewLetter)
        {
            return false;
        }

        // WB8 to WB12: digits, digits against letters, and digits round a comma or a full stop.
        bool digitBefore = before == WordBreakClass.Numeric;
        bool digitAfter = after == WordBreakClass.Numeric;
        if ((digitBefore || IsLetter(before)) && digitAfter)
        {
            return false;
        }

        if (digitBefore && IsLetter(after))
        {
            return false;
        }

        if (previous == WordBreakClass.Numeric && JoinsDigits(before) && digitAfter)
        {
            return false;
        }

        if (digitBefore && JoinsDigits(after) && afterNext == WordBreakClass.Numeric)
        {
            return false;
        }

        // WB13 to WB13b: katakana, and what an underscore joins.
        if (before == WordBreakClass.Katakana && after == WordBreakClass.Katakana)
        {
            return false;
        }

        bool joinableBefore = IsLetter(before) || digitBefore
            || before is WordBreakClass.Katakana or WordBreakClass.ExtendNumLet;
        if (joinableBefore && after == WordBreakClass.ExtendNumLet)
        {
            return false;
        }

        bool joinableAfter = IsLetter(after) || digitAfter || after == WordBreakClass.Katakana;
        if (before == WordBreakClass.ExtendNumLet && joinableAfter)
        {
            return false;
        }

        // WB15 and WB16: between the two regional indicators of a flag.
        bool flagHalf = regionalIndicators % 2 == 1;
        if (before == WordBreakClass.RegionalIndicator && after == WordBreakClass.RegionalIndicator && flagHalf)
        {
            return false;
        }

        // WB999.
        return true;
    }
}
