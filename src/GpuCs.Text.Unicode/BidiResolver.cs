namespace GpuCs.Text.Unicode;

/// <summary>
/// The Unicode bidirectional algorithm (UAX #9) up to a paragraph's embedding levels: rules P2 and P3, X1 to X10,
/// W1 to W7, N0 to N2, I1 and I2, written from the standard. <see cref="ResetLineEnds"/> is rule L1, for a line.
/// A resolver keeps its buffers, so resolving allocates only when a paragraph is longer than any before it; it is
/// not for two threads at once.
/// </summary>
public sealed class BidiResolver
{
    private const ulong IsolateInitiators =
        1UL << (int)BidiClass.LeftToRightIsolate | 1UL << (int)BidiClass.RightToLeftIsolate |
        1UL << (int)BidiClass.FirstStrongIsolate;
    private const ulong IsolateControls =
        1UL << (int)BidiClass.LeftToRightIsolate | 1UL << (int)BidiClass.RightToLeftIsolate |
        1UL << (int)BidiClass.FirstStrongIsolate | 1UL << (int)BidiClass.PopDirectionalIsolate;
    private const ulong NeutralsAndIsolates =
        1UL << (int)BidiClass.ParagraphSeparator | 1UL << (int)BidiClass.SegmentSeparator |
        1UL << (int)BidiClass.WhiteSpace | 1UL << (int)BidiClass.OtherNeutral |
        1UL << (int)BidiClass.LeftToRightIsolate | 1UL << (int)BidiClass.RightToLeftIsolate |
        1UL << (int)BidiClass.FirstStrongIsolate | 1UL << (int)BidiClass.PopDirectionalIsolate;

    /// <summary>The deepest embedding level (BD2).</summary>
    public const int MaxDepth = 125;

    // The directional status stack holds the paragraph's entry and up to MaxDepth more (rule X1).
    private const int StackSize = MaxDepth + 2;

    // The most openers kept while pairing brackets (BD16).
    private const int BracketStackSize = 63;

    private const uint CarriageReturn = 0x000D;
    private const uint LineFeed = 0x000A;

    private readonly sbyte[] _stackLevels = new sbyte[StackSize];
    private readonly OverrideStatus[] _stackOverrides = new OverrideStatus[StackSize];
    private readonly bool[] _stackIsolates = new bool[StackSize];
    private readonly int[] _bracketPositions = new int[BracketStackSize];
    private readonly uint[] _bracketClosers = new uint[BracketStackSize];

    private BidiClass[] _classes = [];
    private BidiClass[] _resolved = [];
    private int[] _matching = [];
    private int[] _isolateStack = [];
    private int[] _kept = [];
    private int[] _keptPosition = [];
    private int[] _sequence = [];
    private int[] _pairCloses = [];

    // The levels rules X1 to X8 gave, which the level runs are read from while I1 and I2 raise the levels given out.
    private sbyte[] _explicitLevels = [];

    private enum OverrideStatus : byte
    {
        Neutral,
        LeftToRight,
        RightToLeft,
    }

    /// <summary>
    /// Resolves the paragraph at the start of <paramref name="text"/>: up to and including its first paragraph
    /// separator (a carriage return and line feed together are one), or all of it. Returns the paragraph's length
    /// and writes that many <paramref name="levels"/>. A character the algorithm removes (an embedding or
    /// override control, a boundary neutral) is given the level of the character before it, the paragraph's at
    /// the start.
    /// </summary>
    public int ResolveParagraph(
        ReadOnlySpan<uint> text, BidiDirection direction, Span<sbyte> levels, out sbyte baseLevel)
    {
        Reserve(text.Length);
        int length = 0;
        while (length < text.Length)
        {
            BidiClass bidiClass = UnicodeTables.BidiClassOf(text[length]);
            _classes[length] = bidiClass;
            length++;
            if (bidiClass == BidiClass.ParagraphSeparator)
            {
                bool lineFeedFollows = text[length - 1] == CarriageReturn
                    && length < text.Length && text[length] == LineFeed;
                if (lineFeedFollows)
                {
                    _classes[length] = BidiClass.ParagraphSeparator;
                    length++;
                }

                break;
            }
        }

        baseLevel = Resolve(length, text[..length], direction, levels[..length]);
        return length;
    }

    /// <summary>
    /// Resolves one paragraph given as classes, as BidiTest.txt gives them: there are no characters, so no
    /// brackets are paired (rule N0).
    /// </summary>
    internal sbyte ResolveClasses(ReadOnlySpan<BidiClass> classes, BidiDirection direction, Span<sbyte> levels)
    {
        Reserve(classes.Length);
        classes.CopyTo(_classes);
        return Resolve(classes.Length, default, direction, levels);
    }

    /// <summary>
    /// Rule L1 for one line: segment and paragraph separators, and the white space and isolate controls before
    /// them or at the line's end, go back to the paragraph's level. <paramref name="classes"/> are the
    /// characters' own classes, not resolved ones.
    /// </summary>
    public static void ResetLineEnds(ReadOnlySpan<BidiClass> classes, Span<sbyte> levels, sbyte baseLevel)
    {
        bool trailing = true;
        for (int index = classes.Length - 1; index >= 0; index--)
        {
            BidiClass bidiClass = classes[index];
            if (bidiClass is BidiClass.SegmentSeparator or BidiClass.ParagraphSeparator)
            {
                levels[index] = baseLevel;
                trailing = true;
            }
            else if (bidiClass == BidiClass.WhiteSpace || IsIsolateControl(bidiClass) || IsRemoved(bidiClass))
            {
                if (trailing)
                {
                    levels[index] = baseLevel;
                }
            }
            else
            {
                trailing = false;
            }
        }
    }

    /// <summary>A character's Bidi_Class, from Unicode <see cref="UnicodeVersion"/>.</summary>
    public static BidiClass ClassOf(uint codePoint)
    {
        return UnicodeTables.BidiClassOf(codePoint);
    }

    /// <summary>The version of the Unicode Character Database the tables were written from.</summary>
    public static string UnicodeVersion => UnicodeTables.Version;

    private void Reserve(int length)
    {
        if (_classes.Length >= length)
        {
            return;
        }

        int size = Math.Max(length, _classes.Length * 2);
        _classes = new BidiClass[size];
        _resolved = new BidiClass[size];
        _matching = new int[size];
        _isolateStack = new int[size];
        _kept = new int[size];
        _keptPosition = new int[size];
        _sequence = new int[size];
        _pairCloses = new int[size];
        _explicitLevels = new sbyte[size];
    }

    // _classes[..length] is the paragraph. text is its characters, or empty when only classes are known.
    private sbyte Resolve(int length, ReadOnlySpan<uint> text, BidiDirection direction, Span<sbyte> levels)
    {
        ReadOnlySpan<BidiClass> classes = _classes.AsSpan(0, length);
        MatchIsolates(classes);

        sbyte baseLevel = direction switch
        {
            BidiDirection.LeftToRight => 0,
            BidiDirection.RightToLeft => 1,
            _ => (sbyte)(FirstStrongIsRightToLeft(classes, 0, length) ? 1 : 0),
        };

        int keptCount = ResolveExplicitLevels(classes, baseLevel, levels);
        levels.CopyTo(_explicitLevels);
        ResolveSequences(classes, text, keptCount, baseLevel, levels);
        LevelRemoved(classes, baseLevel, levels);
        return baseLevel;
    }

    // BD9: each isolate initiator's matching pop, and each pop's initiator, or -1.
    private void MatchIsolates(ReadOnlySpan<BidiClass> classes)
    {
        int open = 0;
        for (int index = 0; index < classes.Length; index++)
        {
            _matching[index] = -1;
            BidiClass bidiClass = classes[index];
            if (IsIsolateInitiator(bidiClass))
            {
                _isolateStack[open++] = index;
            }
            else if (bidiClass == BidiClass.PopDirectionalIsolate && open > 0)
            {
                int initiator = _isolateStack[--open];
                _matching[initiator] = index;
                _matching[index] = initiator;
            }
        }
    }

    // P2 and P3 over [from, to): the first strong character's direction, passing over isolates.
    private bool FirstStrongIsRightToLeft(ReadOnlySpan<BidiClass> classes, int from, int to)
    {
        int index = from;
        while (index < to)
        {
            BidiClass bidiClass = classes[index];
            if (bidiClass == BidiClass.LeftToRight)
            {
                return false;
            }

            if (bidiClass is BidiClass.RightToLeft or BidiClass.ArabicLetter)
            {
                return true;
            }

            if (IsIsolateInitiator(bidiClass))
            {
                int pop = _matching[index];
                if (pop < 0)
                {
                    return false;
                }

                index = pop;
            }

            index++;
        }

        return false;
    }

    // X1 to X9: each kept character's level, and its class after any override. Returns how many were kept, their
    // places in _kept.
    private int ResolveExplicitLevels(ReadOnlySpan<BidiClass> classes, sbyte baseLevel, Span<sbyte> levels)
    {
        int depth = 0;
        _stackLevels[0] = baseLevel;
        _stackOverrides[0] = OverrideStatus.Neutral;
        _stackIsolates[0] = false;
        int overflowIsolates = 0;
        int overflowEmbeddings = 0;
        int validIsolates = 0;
        int keptCount = 0;

        for (int index = 0; index < classes.Length; index++)
        {
            BidiClass bidiClass = classes[index];
            sbyte level = _stackLevels[depth];
            bool kept = true;
            switch (bidiClass)
            {
                case BidiClass.RightToLeftEmbedding:
                case BidiClass.LeftToRightEmbedding:
                case BidiClass.RightToLeftOverride:
                case BidiClass.LeftToRightOverride:
                    {
                        bool rightToLeft = bidiClass is BidiClass.RightToLeftEmbedding or BidiClass.RightToLeftOverride;
                        int next = NextLevel(level, rightToLeft);
                        if (next <= MaxDepth && overflowIsolates == 0 && overflowEmbeddings == 0)
                        {
                            depth++;
                            _stackLevels[depth] = (sbyte)next;
                            _stackOverrides[depth] = bidiClass switch
                            {
                                BidiClass.RightToLeftOverride => OverrideStatus.RightToLeft,
                                BidiClass.LeftToRightOverride => OverrideStatus.LeftToRight,
                                _ => OverrideStatus.Neutral,
                            };
                            _stackIsolates[depth] = false;
                        }
                        else if (overflowIsolates == 0)
                        {
                            overflowEmbeddings++;
                        }

                        kept = false;
                        break;
                    }

                case BidiClass.RightToLeftIsolate:
                case BidiClass.LeftToRightIsolate:
                case BidiClass.FirstStrongIsolate:
                    {
                        levels[index] = level;
                        _resolved[index] = Overridden(bidiClass, _stackOverrides[depth]);
                        bool rightToLeft = bidiClass == BidiClass.RightToLeftIsolate;
                        if (bidiClass == BidiClass.FirstStrongIsolate)
                        {
                            int pop = _matching[index];
                            int end = pop >= 0 ? pop : classes.Length;
                            rightToLeft = FirstStrongIsRightToLeft(classes, index + 1, end);
                        }

                        int next = NextLevel(level, rightToLeft);
                        if (next <= MaxDepth && overflowIsolates == 0 && overflowEmbeddings == 0)
                        {
                            validIsolates++;
                            depth++;
                            _stackLevels[depth] = (sbyte)next;
                            _stackOverrides[depth] = OverrideStatus.Neutral;
                            _stackIsolates[depth] = true;
                        }
                        else
                        {
                            overflowIsolates++;
                        }

                        break;
                    }

                case BidiClass.PopDirectionalIsolate:
                    {
                        if (overflowIsolates > 0)
                        {
                            overflowIsolates--;
                        }
                        else if (validIsolates > 0)
                        {
                            overflowEmbeddings = 0;
                            while (!_stackIsolates[depth])
                            {
                                depth--;
                            }

                            depth--;
                            validIsolates--;
                        }

                        levels[index] = _stackLevels[depth];
                        _resolved[index] = Overridden(bidiClass, _stackOverrides[depth]);
                        break;
                    }

                case BidiClass.PopDirectionalFormat:
                    {
                        if (overflowIsolates == 0)
                        {
                            if (overflowEmbeddings > 0)
                            {
                                overflowEmbeddings--;
                            }
                            else if (!_stackIsolates[depth] && depth >= 1)
                            {
                                depth--;
                            }
                        }

                        kept = false;
                        break;
                    }

                case BidiClass.ParagraphSeparator:
                    levels[index] = baseLevel;
                    _resolved[index] = bidiClass;
                    break;

                case BidiClass.BoundaryNeutral:
                    kept = false;
                    break;

                default:
                    levels[index] = level;
                    _resolved[index] = Overridden(bidiClass, _stackOverrides[depth]);
                    break;
            }

            if (kept)
            {
                _keptPosition[index] = keptCount;
                _kept[keptCount++] = index;
            }
            else
            {
                _resolved[index] = BidiClass.BoundaryNeutral;
            }
        }

        return keptCount;
    }

    // The next odd level above, or the next even one.
    private static int NextLevel(int level, bool rightToLeft)
    {
        return rightToLeft ? (level + 1) | 1 : (level + 2) & ~1;
    }

    private static BidiClass Overridden(BidiClass bidiClass, OverrideStatus status)
    {
        return status switch
        {
            OverrideStatus.LeftToRight => BidiClass.LeftToRight,
            OverrideStatus.RightToLeft => BidiClass.RightToLeft,
            _ => bidiClass,
        };
    }

    // X10: each isolating run sequence (BD13) in turn, gathered into _sequence and resolved.
    private void ResolveSequences(
        ReadOnlySpan<BidiClass> classes, ReadOnlySpan<uint> text, int keptCount, sbyte baseLevel, Span<sbyte> levels)
    {
        for (int runStart = 0; runStart < keptCount; runStart = RunEnd(runStart, keptCount))
        {
            int first = _kept[runStart];
            bool continuesAnIsolate = classes[first] == BidiClass.PopDirectionalIsolate && _matching[first] >= 0
                && runStart > 0;
            if (continuesAnIsolate)
            {
                // Gathered already, after the run its initiator ended.
                continue;
            }

            int count = 0;
            int at = runStart;
            int lastRunEnd;
            while (true)
            {
                lastRunEnd = RunEnd(at, keptCount);
                for (int position = at; position < lastRunEnd; position++)
                {
                    _sequence[count++] = _kept[position];
                }

                int last = _kept[lastRunEnd - 1];
                int pop = IsIsolateInitiator(classes[last]) ? _matching[last] : -1;
                if (pop < 0 || _keptPosition[pop] < lastRunEnd)
                {
                    break;
                }

                at = _keptPosition[pop];
            }

            sbyte level = _explicitLevels[first];
            int levelBefore = runStart > 0 ? _explicitLevels[_kept[runStart - 1]] : baseLevel;
            int lastKept = _sequence[count - 1];
            bool endsInAnIsolate = IsIsolateInitiator(classes[lastKept]);
            bool characterAfter = lastRunEnd < keptCount && !endsInAnIsolate;
            int levelAfter = characterAfter ? _explicitLevels[_kept[lastRunEnd]] : baseLevel;
            BidiClass startOfSequence = DirectionOf(Math.Max(level, levelBefore));
            BidiClass endOfSequence = DirectionOf(Math.Max(level, levelAfter));

            ReadOnlySpan<int> sequence = _sequence.AsSpan(0, count);
            ResolveWeakTypes(sequence, startOfSequence);
            if (!text.IsEmpty)
            {
                ResolveBrackets(sequence, classes, text, startOfSequence, DirectionOf(level));
            }

            ResolveNeutrals(sequence, startOfSequence, endOfSequence, DirectionOf(level));
            ResolveImplicitLevels(sequence, levels);
        }
    }

    // Where the level run at a kept position ends: the first kept position past it.
    private int RunEnd(int position, int keptCount)
    {
        sbyte level = _explicitLevels[_kept[position]];
        int end = position + 1;
        while (end < keptCount && _explicitLevels[_kept[end]] == level)
        {
            end++;
        }

        return end;
    }

    private static BidiClass DirectionOf(int level)
    {
        return (level & 1) != 0 ? BidiClass.RightToLeft : BidiClass.LeftToRight;
    }

    // W1 to W7 over one sequence.
    private void ResolveWeakTypes(ReadOnlySpan<int> sequence, BidiClass startOfSequence)
    {
        // W1, W2, W3 in one pass. W1 takes the class before as W1 left it; W2 looks back for a strong one.
        BidiClass before = startOfSequence;
        BidiClass lastStrong = startOfSequence;
        foreach (int index in sequence)
        {
            BidiClass bidiClass = _resolved[index];
            if (bidiClass == BidiClass.NonspacingMark)
            {
                bool afterIsolateControl = IsIsolateControl(before);
                bidiClass = afterIsolateControl ? BidiClass.OtherNeutral : before;
            }

            before = bidiClass;
            if (bidiClass is BidiClass.LeftToRight or BidiClass.RightToLeft or BidiClass.ArabicLetter)
            {
                lastStrong = bidiClass;
            }

            if (bidiClass == BidiClass.EuropeanNumber && lastStrong == BidiClass.ArabicLetter)
            {
                bidiClass = BidiClass.ArabicNumber;
            }
            else if (bidiClass == BidiClass.ArabicLetter)
            {
                bidiClass = BidiClass.RightToLeft;
            }

            _resolved[index] = bidiClass;
        }

        // W4: one separator between two numbers of a kind becomes that kind.
        for (int position = 1; position < sequence.Length - 1; position++)
        {
            BidiClass bidiClass = _resolved[sequence[position]];
            BidiClass previous = _resolved[sequence[position - 1]];
            BidiClass next = _resolved[sequence[position + 1]];
            if (previous != next)
            {
                continue;
            }

            bool betweenEuropean = previous == BidiClass.EuropeanNumber
                && bidiClass is BidiClass.EuropeanSeparator or BidiClass.CommonSeparator;
            bool betweenArabic = previous == BidiClass.ArabicNumber && bidiClass == BidiClass.CommonSeparator;
            if (betweenEuropean || betweenArabic)
            {
                _resolved[sequence[position]] = previous;
            }
        }

        // W5: terminators next to a European number become European numbers. W6: what separators and terminators
        // are left become neutral.
        int scan = 0;
        while (scan < sequence.Length)
        {
            BidiClass bidiClass = _resolved[sequence[scan]];
            if (bidiClass == BidiClass.EuropeanTerminator)
            {
                int end = scan;
                while (end < sequence.Length && _resolved[sequence[end]] == BidiClass.EuropeanTerminator)
                {
                    end++;
                }

                bool numberBefore = scan > 0 && _resolved[sequence[scan - 1]] == BidiClass.EuropeanNumber;
                bool numberAfter = end < sequence.Length && _resolved[sequence[end]] == BidiClass.EuropeanNumber;
                BidiClass becomes = numberBefore || numberAfter ? BidiClass.EuropeanNumber : BidiClass.OtherNeutral;
                for (int position = scan; position < end; position++)
                {
                    _resolved[sequence[position]] = becomes;
                }

                scan = end;
                continue;
            }

            if (bidiClass is BidiClass.EuropeanSeparator or BidiClass.CommonSeparator)
            {
                _resolved[sequence[scan]] = BidiClass.OtherNeutral;
            }

            scan++;
        }

        // W7: a European number after a left-to-right letter is left to right.
        lastStrong = startOfSequence;
        foreach (int index in sequence)
        {
            BidiClass bidiClass = _resolved[index];
            if (bidiClass is BidiClass.LeftToRight or BidiClass.RightToLeft)
            {
                lastStrong = bidiClass;
            }
            else if (bidiClass == BidiClass.EuropeanNumber && lastStrong == BidiClass.LeftToRight)
            {
                _resolved[index] = BidiClass.LeftToRight;
            }
        }
    }

    // N0: bracket pairs (BD16) take the direction of what they hold, or of what came before them.
    private void ResolveBrackets(
        ReadOnlySpan<int> sequence, ReadOnlySpan<BidiClass> classes, ReadOnlySpan<uint> text,
        BidiClass startOfSequence, BidiClass embedding)
    {
        int open = 0;
        bool anyPairs = false;
        for (int position = 0; position < sequence.Length; position++)
        {
            _pairCloses[position] = -1;
            int index = sequence[position];
            if (_resolved[index] != BidiClass.OtherNeutral)
            {
                continue;
            }

            int bracket = BracketIndex(text[index]);
            if (bracket < 0)
            {
                continue;
            }

            if (UnicodeTables.BracketOpens[bracket] != 0)
            {
                if (open == BracketStackSize)
                {
                    // BD16: stop pairing in this sequence. Positions past here keep no pair.
                    _pairCloses.AsSpan(position, sequence.Length - position).Fill(-1);
                    break;
                }

                _bracketPositions[open] = position;
                _bracketClosers[open] = Canonical(UnicodeTables.BracketPairs[bracket]);
                open++;
                continue;
            }

            uint closer = Canonical(text[index]);
            for (int entry = open - 1; entry >= 0; entry--)
            {
                if (_bracketClosers[entry] == closer)
                {
                    _pairCloses[_bracketPositions[entry]] = position;
                    anyPairs = true;
                    open = entry;
                    break;
                }
            }
        }

        if (!anyPairs)
        {
            return;
        }

        BidiClass opposite = embedding == BidiClass.LeftToRight ? BidiClass.RightToLeft : BidiClass.LeftToRight;

        // The strong direction before the opener being looked at, kept up as the openers go by in order: an
        // earlier pair's brackets are settled by then, and count.
        BidiClass strongBefore = startOfSequence;
        int strongScanned = 0;
        for (int opener = 0; opener < sequence.Length; opener++)
        {
            int closerPosition = _pairCloses[opener];
            if (closerPosition < 0)
            {
                continue;
            }

            for (; strongScanned < opener; strongScanned++)
            {
                BidiClass strong = StrongDirection(_resolved[sequence[strongScanned]]);
                if (strong != BidiClass.OtherNeutral)
                {
                    strongBefore = strong;
                }
            }

            bool holdsEmbedding = false;
            bool holdsOpposite = false;
            for (int position = opener + 1; position < closerPosition && !holdsEmbedding; position++)
            {
                BidiClass strong = StrongDirection(_resolved[sequence[position]]);
                holdsEmbedding = strong == embedding;
                holdsOpposite |= strong == opposite;
            }

            BidiClass becomes;
            if (holdsEmbedding)
            {
                becomes = embedding;
            }
            else if (holdsOpposite)
            {
                becomes = strongBefore == opposite ? opposite : embedding;
            }
            else
            {
                continue;
            }

            SetBracket(sequence, classes, opener, becomes);
            SetBracket(sequence, classes, closerPosition, becomes);
        }
    }

    // A bracket's new direction, and the same for the nonspacing marks that follow it.
    private void SetBracket(
        ReadOnlySpan<int> sequence, ReadOnlySpan<BidiClass> classes, int position, BidiClass becomes)
    {
        _resolved[sequence[position]] = becomes;
        for (int mark = position + 1; mark < sequence.Length; mark++)
        {
            if (classes[sequence[mark]] != BidiClass.NonspacingMark)
            {
                break;
            }

            _resolved[sequence[mark]] = becomes;
        }
    }

    // For N0 to N2 a number counts as right to left. OtherNeutral stands for "not strong".
    private static BidiClass StrongDirection(BidiClass bidiClass)
    {
        return bidiClass switch
        {
            BidiClass.LeftToRight => BidiClass.LeftToRight,
            BidiClass.RightToLeft or BidiClass.EuropeanNumber or BidiClass.ArabicNumber => BidiClass.RightToLeft,
            _ => BidiClass.OtherNeutral,
        };
    }

    private static int BracketIndex(uint codePoint)
    {
        return UnicodeTables.Brackets.BinarySearch(codePoint);
    }

    // The angle brackets at U+2329 and U+232A are canonically the CJK ones, and pair with them.
    private static uint Canonical(uint bracket)
    {
        return bracket switch
        {
            0x2329 => 0x3008,
            0x232A => 0x3009,
            _ => bracket,
        };
    }

    // N1 and N2: a run of neutrals takes the direction both its sides have, or the embedding's.
    private void ResolveNeutrals(
        ReadOnlySpan<int> sequence, BidiClass startOfSequence, BidiClass endOfSequence, BidiClass embedding)
    {
        BidiClass before = startOfSequence;
        int scan = 0;
        while (scan < sequence.Length)
        {
            BidiClass bidiClass = _resolved[sequence[scan]];
            if (!IsNeutralOrIsolate(bidiClass))
            {
                before = StrongDirection(bidiClass);
                scan++;
                continue;
            }

            int end = scan;
            while (end < sequence.Length && IsNeutralOrIsolate(_resolved[sequence[end]]))
            {
                end++;
            }

            BidiClass after = end < sequence.Length ? StrongDirection(_resolved[sequence[end]]) : endOfSequence;
            BidiClass becomes = before == after ? before : embedding;
            for (int position = scan; position < end; position++)
            {
                _resolved[sequence[position]] = becomes;
            }

            scan = end;
        }
    }

    // I1 and I2.
    private void ResolveImplicitLevels(ReadOnlySpan<int> sequence, Span<sbyte> levels)
    {
        foreach (int index in sequence)
        {
            BidiClass bidiClass = _resolved[index];
            bool odd = (levels[index] & 1) != 0;
            int raise;
            if (odd)
            {
                raise = bidiClass == BidiClass.RightToLeft ? 0 : 1;
            }
            else
            {
                raise = bidiClass switch
                {
                    BidiClass.RightToLeft => 1,
                    BidiClass.ArabicNumber or BidiClass.EuropeanNumber => 2,
                    _ => 0,
                };
            }

            levels[index] = (sbyte)(levels[index] + raise);
        }
    }

    // A removed character has no level of its own: it takes the one before it, as SheenBidi gives it.
    private static void LevelRemoved(ReadOnlySpan<BidiClass> classes, sbyte baseLevel, Span<sbyte> levels)
    {
        sbyte level = baseLevel;
        for (int index = 0; index < classes.Length; index++)
        {
            if (IsRemoved(classes[index]))
            {
                levels[index] = level;
            }
            else
            {
                level = levels[index];
            }
        }
    }

    /// <summary>Whether rule X9 removes a character of this class.</summary>
    internal static bool IsRemoved(BidiClass bidiClass)
    {
        return bidiClass is BidiClass.LeftToRightEmbedding or BidiClass.RightToLeftEmbedding
            or BidiClass.LeftToRightOverride or BidiClass.RightToLeftOverride
            or BidiClass.PopDirectionalFormat or BidiClass.BoundaryNeutral;
    }

    private static bool IsIsolateInitiator(BidiClass bidiClass)
    {
        return ClassSet.Has(IsolateInitiators, (int)bidiClass);
    }

    private static bool IsIsolateControl(BidiClass bidiClass)
    {
        return ClassSet.Has(IsolateControls, (int)bidiClass);
    }

    private static bool IsNeutralOrIsolate(BidiClass bidiClass)
    {
        return ClassSet.Has(NeutralsAndIsolates, (int)bidiClass);
    }
}
