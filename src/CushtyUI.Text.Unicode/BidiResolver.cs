namespace CushtyUI.Text.Unicode;

/// <summary>
/// The Unicode bidirectional algorithm (UAX #9) up to a paragraph's embedding levels: rules P2 and P3, X1 to X10,
/// W1 to W7, N0 to N2, I1 and I2, written from the standard. <see cref="ResetLineEnds"/> is rule L1, for a line.
/// A resolver keeps its buffers, so resolving allocates only when a paragraph is longer than any before it; it is
/// not for two threads at once.
/// </summary>
/// <remarks>
/// The rules after X9 go a run at a time, not a character at a time: kept characters side by side with one class
/// and one level are one run, as a word is. A run starts at its first kept character and goes on to the next run's
/// start, so the characters X9 removes between them take its level, the level of the character before them.
/// </remarks>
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

    // Separators are a run each, as rule W4 looks for one alone between two numbers.
    private const ulong Separators =
        1UL << (int)BidiClass.EuropeanSeparator | 1UL << (int)BidiClass.CommonSeparator;

    // Strong classes that no rule after X9 changes but W3, which makes an Arabic letter right to left.
    private const ulong Strong =
        1UL << (int)BidiClass.LeftToRight | 1UL << (int)BidiClass.RightToLeft | 1UL << (int)BidiClass.ArabicLetter;

    // Neutrals that no rule changes before N1 (a bracket aside).
    private const ulong PlainNeutrals =
        1UL << (int)BidiClass.SegmentSeparator | 1UL << (int)BidiClass.WhiteSpace |
        1UL << (int)BidiClass.OtherNeutral;

    /// <summary>The deepest embedding level (BD2).</summary>
    public const int MaxDepth = 125;

    // The directional status stack holds the paragraph's entry and up to MaxDepth more (rule X1).
    private const int StackSize = MaxDepth + 2;

    // The most openers kept while pairing brackets (BD16).
    private const int BracketStackSize = 63;

    private const int NoBracket = -1;
    private const int NoIsolate = -1;

    private const uint CarriageReturn = 0x000D;
    private const uint LineFeed = 0x000A;

    private readonly sbyte[] _stackLevels = new sbyte[StackSize];
    private readonly OverrideStatus[] _stackOverrides = new OverrideStatus[StackSize];
    private readonly bool[] _stackIsolates = new bool[StackSize];
    private readonly int[] _bracketPositions = new int[BracketStackSize];
    private readonly uint[] _bracketClosers = new uint[BracketStackSize];

    private BidiClass[] _classes = [];

    // The runs in text order: where each starts (and after the last, the paragraph's end), its level from rules X1
    // to X8 and its class, which rule W1 has already given a nonspacing mark.
    private int[] _runStarts = [];
    private sbyte[] _runLevels = [];
    private BidiClass[] _runClasses = [];

    // For a run that is a bracket (and any nonspacing marks after it), the bracket's place in UnicodeTables.Brackets;
    // NoBracket for any other run.
    private int[] _runBrackets = [];

    // A run that takes no more characters: a separator, an isolate control, a bracket (which takes marks only).
    private bool[] _runsClosed = [];

    // BD9: an isolate initiator's run's matching PDI run, and that PDI run's initiator run, or NoIsolate.
    private int[] _runIsolates = [];
    private int[] _openIsolates = [];
    private int _runCount;

    // The isolating run sequence being resolved: its runs, and their classes as the rules change them.
    private int[] _sequence = [];
    private BidiClass[] _sequenceClasses = [];

    // The positions in the sequence of its brackets, and for each that opens a pair, where its closer is, or -1.
    private int[] _sequenceBrackets = [];
    private int[] _pairCloses = [];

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
        if (_runStarts.Length > length)
        {
            return;
        }

        int size = Math.Max(length, _classes.Length * 2);
        _classes = new BidiClass[size];
        _runStarts = new int[size + 1];
        _runLevels = new sbyte[size];
        _runClasses = new BidiClass[size];
        _runBrackets = new int[size];
        _runsClosed = new bool[size];
        _runIsolates = new int[size];
        _openIsolates = new int[size];
        _sequence = new int[size];
        _sequenceClasses = new BidiClass[size];
        _sequenceBrackets = new int[size];
        _pairCloses = new int[size];
    }

    // _classes[..length] is the paragraph. text is its characters, or empty when only classes are known.
    private sbyte Resolve(int length, ReadOnlySpan<uint> text, BidiDirection direction, Span<sbyte> levels)
    {
        ReadOnlySpan<BidiClass> classes = _classes.AsSpan(0, length);
        sbyte baseLevel = direction switch
        {
            BidiDirection.LeftToRight => 0,
            BidiDirection.RightToLeft => 1,
            _ => (sbyte)(FirstStrongIsRightToLeft(classes, 0, withinIsolate: false) ? 1 : 0),
        };

        BuildRuns(classes, text, baseLevel);
        ResolveSequences(classes, baseLevel, levels);
        return baseLevel;
    }

    // P2 and P3 from `from`: the first strong character's direction, passing over isolates (BD9). Within an
    // isolate the search ends at the PDI that closes it.
    private static bool FirstStrongIsRightToLeft(ReadOnlySpan<BidiClass> classes, int from, bool withinIsolate)
    {
        int depth = 0;
        for (int index = from; index < classes.Length; index++)
        {
            BidiClass bidiClass = classes[index];
            if (IsIsolateInitiator(bidiClass))
            {
                depth++;
                continue;
            }

            if (bidiClass == BidiClass.PopDirectionalIsolate)
            {
                if (depth == 0 && withinIsolate)
                {
                    return false;
                }

                depth = Math.Max(depth - 1, 0);
                continue;
            }

            if (depth > 0)
            {
                continue;
            }

            if (bidiClass == BidiClass.LeftToRight)
            {
                return false;
            }

            if (bidiClass is BidiClass.RightToLeft or BidiClass.ArabicLetter)
            {
                return true;
            }
        }

        return false;
    }

    // X1 to X9, putting each kept character into the runs with its level and its class after any override.
    private void BuildRuns(ReadOnlySpan<BidiClass> classes, ReadOnlySpan<uint> text, sbyte baseLevel)
    {
        int depth = 0;
        _stackLevels[0] = baseLevel;
        _stackOverrides[0] = OverrideStatus.Neutral;
        _stackIsolates[0] = false;
        int overflowIsolates = 0;
        int overflowEmbeddings = 0;
        int validIsolates = 0;
        int openIsolates = 0;
        _runCount = 0;

        for (int index = 0; index < classes.Length; index++)
        {
            BidiClass bidiClass = classes[index];
            sbyte level = _stackLevels[depth];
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

                        break;
                    }

                case BidiClass.RightToLeftIsolate:
                case BidiClass.LeftToRightIsolate:
                case BidiClass.FirstStrongIsolate:
                    {
                        StartRun(index, Overridden(bidiClass, _stackOverrides[depth]), level, NoBracket, closed: true);
                        _openIsolates[openIsolates++] = _runCount - 1;
                        bool rightToLeft = bidiClass == BidiClass.RightToLeftIsolate;
                        if (bidiClass == BidiClass.FirstStrongIsolate)
                        {
                            rightToLeft = FirstStrongIsRightToLeft(classes, index + 1, withinIsolate: true);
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

                        BidiClass overridden = Overridden(bidiClass, _stackOverrides[depth]);
                        StartRun(index, overridden, _stackLevels[depth], NoBracket, closed: true);
                        if (openIsolates > 0)
                        {
                            int initiator = _openIsolates[--openIsolates];
                            _runIsolates[initiator] = _runCount - 1;
                            _runIsolates[_runCount - 1] = initiator;
                        }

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

                        break;
                    }

                case BidiClass.ParagraphSeparator:
                    Keep(index, bidiClass, baseLevel, NoBracket, baseLevel);
                    break;

                case BidiClass.BoundaryNeutral:
                    break;

                default:
                    {
                        BidiClass overridden = Overridden(bidiClass, _stackOverrides[depth]);
                        bool mayBeBracket = overridden == BidiClass.OtherNeutral && !text.IsEmpty;
                        int bracket = mayBeBracket ? BracketIndex(text[index]) : NoBracket;
                        Keep(index, overridden, level, bracket, baseLevel);
                        index = LastOfLike(classes, index, mayBeBracket);
                        break;
                    }
            }
        }

        _runStarts[_runCount] = classes.Length;
    }

    // The characters after a kept one with its class join the run it went into, at its level and with its class,
    // unless that run takes no more or each might be a bracket. Returns the last of them, or the kept one.
    private int LastOfLike(ReadOnlySpan<BidiClass> classes, int index, bool mayBeBracket)
    {
        if (mayBeBracket || _runsClosed[_runCount - 1])
        {
            return index;
        }

        BidiClass bidiClass = classes[index];
        while (index + 1 < classes.Length && classes[index + 1] == bidiClass)
        {
            index++;
        }

        return index;
    }

    // A kept character joins the last run when it is like it, or starts a run. Rule W1 gives a nonspacing mark the
    // class of the character before it, or sos at the start of its isolating run sequence.
    private void Keep(int index, BidiClass bidiClass, sbyte level, int bracket, sbyte baseLevel)
    {
        int last = _runCount - 1;
        bool inLevelRun = last >= 0 && _runLevels[last] == level;
        if (bidiClass == BidiClass.NonspacingMark)
        {
            KeepMark(index, level, inLevelRun, baseLevel);
            return;
        }

        bool joins = inLevelRun && bracket == NoBracket && _runClasses[last] == bidiClass && !_runsClosed[last];
        if (joins || JoinsOverNeutrals(bidiClass, level))
        {
            return;
        }

        bool separator = ClassSet.Has(Separators, (int)bidiClass);
        StartRun(index, bidiClass, level, bracket, closed: separator || bracket != NoBracket);
    }

    // Rule N1 ahead of time: neutrals between two runs of one strong class take its direction, so the three runs
    // are one. Rules W1 to W7 leave these classes as they are, and N0 changes only brackets, which are runs of
    // their own. Returns whether the character joins the strong run before the neutrals.
    private bool JoinsOverNeutrals(BidiClass bidiClass, sbyte level)
    {
        int neutrals = _runCount - 1;
        int strong = neutrals - 1;
        bool joins = strong >= 0 && ClassSet.Has(Strong, (int)bidiClass)
            && _runClasses[strong] == bidiClass && !_runsClosed[strong] && _runLevels[strong] == level
            && ClassSet.Has(PlainNeutrals, (int)_runClasses[neutrals]) && !_runsClosed[neutrals]
            && _runLevels[neutrals] == level;
        if (joins)
        {
            _runCount = neutrals;
        }

        return joins;
    }

    // W1 for a nonspacing mark.
    private void KeepMark(int index, sbyte level, bool inLevelRun, sbyte baseLevel)
    {
        int last = _runCount - 1;
        if (!inLevelRun)
        {
            // First in its level run, and so in its isolating run sequence: it takes sos.
            int levelBefore = last >= 0 ? _runLevels[last] : baseLevel;
            StartRun(index, DirectionOf(Math.Max(level, levelBefore)), level, NoBracket, closed: false);
            return;
        }

        BidiClass before = _runClasses[last];
        if (IsIsolateControl(before))
        {
            StartRun(index, BidiClass.OtherNeutral, level, NoBracket, closed: false);
        }
        else if (_runsClosed[last] && _runBrackets[last] == NoBracket)
        {
            // After a separator: a separator again, and alone.
            StartRun(index, before, level, NoBracket, closed: true);
        }

        // Otherwise it joins the run before, a bracket's included, with that run's class.
    }

    private void StartRun(int index, BidiClass bidiClass, sbyte level, int bracket, bool closed)
    {
        int run = _runCount++;
        _runStarts[run] = index;
        _runLevels[run] = level;
        _runClasses[run] = bidiClass;
        _runBrackets[run] = bracket;
        _runsClosed[run] = closed;
        _runIsolates[run] = NoIsolate;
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

    // X10: each isolating run sequence (BD13) in turn, gathered into _sequence and resolved, then its levels given
    // out to the characters of its runs.
    private void ResolveSequences(ReadOnlySpan<BidiClass> classes, sbyte baseLevel, Span<sbyte> levels)
    {
        // Removed characters before the first kept one.
        levels[.._runStarts[0]].Fill(baseLevel);

        for (int levelRun = 0; levelRun < _runCount; levelRun = LevelRunEnd(levelRun))
        {
            bool continuesAnIsolate = classes[_runStarts[levelRun]] == BidiClass.PopDirectionalIsolate
                && _runIsolates[levelRun] != NoIsolate;
            if (continuesAnIsolate)
            {
                // Gathered already, after the level run its initiator ended.
                continue;
            }

            int count = 0;
            int bracketCount = 0;
            int at = levelRun;
            int lastLevelRunEnd;
            while (true)
            {
                lastLevelRunEnd = LevelRunEnd(at);
                for (int run = at; run < lastLevelRunEnd; run++)
                {
                    if (_runBrackets[run] != NoBracket)
                    {
                        _sequenceBrackets[bracketCount++] = count;
                    }

                    _sequence[count] = run;
                    _sequenceClasses[count] = _runClasses[run];
                    count++;
                }

                int last = lastLevelRunEnd - 1;
                bool endsInAnIsolate = IsIsolateInitiator(classes[_runStarts[last]]);
                if (!endsInAnIsolate || _runIsolates[last] == NoIsolate)
                {
                    break;
                }

                at = _runIsolates[last];
            }

            sbyte level = _runLevels[levelRun];
            int levelBefore = levelRun > 0 ? _runLevels[levelRun - 1] : baseLevel;
            bool endsInAnInitiator = IsIsolateInitiator(classes[_runStarts[_sequence[count - 1]]]);
            bool runAfter = lastLevelRunEnd < _runCount && !endsInAnInitiator;
            int levelAfter = runAfter ? _runLevels[lastLevelRunEnd] : baseLevel;
            BidiClass startOfSequence = DirectionOf(Math.Max(level, levelBefore));
            BidiClass endOfSequence = DirectionOf(Math.Max(level, levelAfter));

            ReadOnlySpan<int> sequence = _sequence.AsSpan(0, count);
            Span<BidiClass> sequenceClasses = _sequenceClasses.AsSpan(0, count);
            ResolveWeakTypes(sequenceClasses, startOfSequence);
            ReadOnlySpan<int> brackets = _sequenceBrackets.AsSpan(0, bracketCount);
            ResolveBrackets(sequence, brackets, sequenceClasses, startOfSequence, DirectionOf(level));
            ResolveNeutrals(sequenceClasses, startOfSequence, endOfSequence, DirectionOf(level));
            ResolveImplicitLevels(sequence, sequenceClasses, levels);
        }
    }

    // Where the level run at a run ends: the first run past it.
    private int LevelRunEnd(int run)
    {
        sbyte level = _runLevels[run];
        int end = run + 1;
        while (end < _runCount && _runLevels[end] == level)
        {
            end++;
        }

        return end;
    }

    private static BidiClass DirectionOf(int level)
    {
        return (level & 1) != 0 ? BidiClass.RightToLeft : BidiClass.LeftToRight;
    }

    // W2 to W7 over one sequence's runs. W1 was done as the runs were made.
    private static void ResolveWeakTypes(Span<BidiClass> classes, BidiClass startOfSequence)
    {
        // W2 and W3: a European number after an Arabic letter is an Arabic number; Arabic letters are right to
        // left.
        BidiClass lastStrong = startOfSequence;
        for (int position = 0; position < classes.Length; position++)
        {
            BidiClass bidiClass = classes[position];
            if (bidiClass is BidiClass.LeftToRight or BidiClass.RightToLeft)
            {
                lastStrong = bidiClass;
            }
            else if (bidiClass == BidiClass.ArabicLetter)
            {
                lastStrong = bidiClass;
                classes[position] = BidiClass.RightToLeft;
            }
            else if (bidiClass == BidiClass.EuropeanNumber && lastStrong == BidiClass.ArabicLetter)
            {
                classes[position] = BidiClass.ArabicNumber;
            }
        }

        // W4: one separator between two numbers of a kind becomes that kind. A separator is a run alone.
        for (int position = 1; position < classes.Length - 1; position++)
        {
            BidiClass bidiClass = classes[position];
            BidiClass previous = classes[position - 1];
            if (previous != classes[position + 1])
            {
                continue;
            }

            bool betweenEuropean = previous == BidiClass.EuropeanNumber
                && bidiClass is BidiClass.EuropeanSeparator or BidiClass.CommonSeparator;
            bool betweenArabic = previous == BidiClass.ArabicNumber && bidiClass == BidiClass.CommonSeparator;
            if (betweenEuropean || betweenArabic)
            {
                classes[position] = previous;
            }
        }

        // W5: terminators next to a European number become European numbers. W6: what separators and terminators
        // are left become neutral.
        int scan = 0;
        while (scan < classes.Length)
        {
            BidiClass bidiClass = classes[scan];
            if (bidiClass == BidiClass.EuropeanTerminator)
            {
                int end = scan;
                while (end < classes.Length && classes[end] == BidiClass.EuropeanTerminator)
                {
                    end++;
                }

                bool numberBefore = scan > 0 && classes[scan - 1] == BidiClass.EuropeanNumber;
                bool numberAfter = end < classes.Length && classes[end] == BidiClass.EuropeanNumber;
                BidiClass becomes = numberBefore || numberAfter ? BidiClass.EuropeanNumber : BidiClass.OtherNeutral;
                classes[scan..end].Fill(becomes);
                scan = end;
                continue;
            }

            if (ClassSet.Has(Separators, (int)bidiClass))
            {
                classes[scan] = BidiClass.OtherNeutral;
            }

            scan++;
        }

        // W7: a European number after a left-to-right letter is left to right.
        lastStrong = startOfSequence;
        for (int position = 0; position < classes.Length; position++)
        {
            BidiClass bidiClass = classes[position];
            if (bidiClass is BidiClass.LeftToRight or BidiClass.RightToLeft)
            {
                lastStrong = bidiClass;
            }
            else if (bidiClass == BidiClass.EuropeanNumber && lastStrong == BidiClass.LeftToRight)
            {
                classes[position] = BidiClass.LeftToRight;
            }
        }
    }

    // N0: bracket pairs (BD16) take the direction of what they hold, or of what came before them. A bracket's run
    // holds the nonspacing marks after it too, which change with it.
    private void ResolveBrackets(
        ReadOnlySpan<int> sequence, ReadOnlySpan<int> brackets, Span<BidiClass> classes, BidiClass startOfSequence,
        BidiClass embedding)
    {
        int open = 0;
        bool anyPairs = false;
        for (int bracket = 0; bracket < brackets.Length; bracket++)
        {
            _pairCloses[bracket] = -1;
            int position = brackets[bracket];
            int character = _runBrackets[sequence[position]];
            if (UnicodeTables.BracketOpens[character] != 0)
            {
                if (open == BracketStackSize)
                {
                    // BD16: stop pairing in this sequence. Brackets past here keep no pair.
                    _pairCloses.AsSpan(bracket, brackets.Length - bracket).Fill(-1);
                    break;
                }

                _bracketPositions[open] = bracket;
                _bracketClosers[open] = Canonical(UnicodeTables.BracketPairs[character]);
                open++;
                continue;
            }

            uint closer = Canonical(UnicodeTables.Brackets[character]);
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

        for (int bracket = 0; bracket < brackets.Length; bracket++)
        {
            int closerPosition = _pairCloses[bracket];
            if (closerPosition < 0)
            {
                continue;
            }

            int opener = brackets[bracket];
            bool holdsEmbedding = false;
            bool holdsOpposite = false;
            for (int position = opener + 1; position < closerPosition && !holdsEmbedding; position++)
            {
                BidiClass strong = StrongDirection(classes[position]);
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
                becomes = StrongBefore(classes, opener, startOfSequence) == opposite ? opposite : embedding;
            }
            else
            {
                continue;
            }

            classes[opener] = becomes;
            classes[closerPosition] = becomes;
        }
    }

    // N0 c: the strong direction before a bracket. The pairs before it are settled by then, and count.
    private static BidiClass StrongBefore(ReadOnlySpan<BidiClass> classes, int position, BidiClass startOfSequence)
    {
        for (int before = position - 1; before >= 0; before--)
        {
            BidiClass strong = StrongDirection(classes[before]);
            if (strong != BidiClass.OtherNeutral)
            {
                return strong;
            }
        }

        return startOfSequence;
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
        int index = UnicodeTables.Brackets.BinarySearch(codePoint);
        return index >= 0 ? index : NoBracket;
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
    private static void ResolveNeutrals(
        Span<BidiClass> classes, BidiClass startOfSequence, BidiClass endOfSequence, BidiClass embedding)
    {
        BidiClass before = startOfSequence;
        int scan = 0;
        while (scan < classes.Length)
        {
            BidiClass bidiClass = classes[scan];
            if (!IsNeutralOrIsolate(bidiClass))
            {
                before = StrongDirection(bidiClass);
                scan++;
                continue;
            }

            int end = scan + 1;
            while (end < classes.Length && IsNeutralOrIsolate(classes[end]))
            {
                end++;
            }

            BidiClass after = end < classes.Length ? StrongDirection(classes[end]) : endOfSequence;
            BidiClass becomes = before == after ? before : embedding;
            classes[scan..end].Fill(becomes);
            scan = end;
        }
    }

    // I1 and I2, given out to each run's characters and the removed ones after them.
    private void ResolveImplicitLevels(ReadOnlySpan<int> sequence, ReadOnlySpan<BidiClass> classes, Span<sbyte> levels)
    {
        for (int position = 0; position < sequence.Length; position++)
        {
            int run = sequence[position];
            sbyte level = ImplicitLevel(_runLevels[run], classes[position]);
            levels[_runStarts[run].._runStarts[run + 1]].Fill(level);
        }
    }

    private static sbyte ImplicitLevel(sbyte level, BidiClass bidiClass)
    {
        int raise;
        if ((level & 1) != 0)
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

        return (sbyte)(level + raise);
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
