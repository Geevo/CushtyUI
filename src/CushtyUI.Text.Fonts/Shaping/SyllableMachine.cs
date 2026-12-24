namespace CushtyUI.Text.Fonts;

/// <summary>
/// Finds the syllables of a run as the Indic, Khmer, Myanmar and USE shapers see them: walks one of the state
/// machines of <see cref="SyllableMachines"/> over the characters' categories as the code Ragel writes for
/// HarfBuzz does, and numbers each syllable it finds in the glyphs' syllable byte, a serial over the type
/// (Follows HarfBuzz 14.1.0's src/hb-ot-shaper-indic-machine.hh and its Khmer, Myanmar and USE kin, Old MIT
/// License).
/// </summary>
internal static class SyllableMachine
{
    private const int MarkEnd = 1;
    private const int FoundThrough = 2;
    private const int FoundBefore = 3;
    private const int FoundToEnd = 4;
    private const int FoundByAct = 5;
    private const int NoAct = 255;

    /// <summary>
    /// Finds the syllables of <paramref name="categories"/>, the categories the machine reads in order; a
    /// syllable from position ts to te covers the buffer's glyphs from <paramref name="glyphAt"/>[ts] to
    /// <paramref name="glyphAt"/>[te], which has one entry more than the categories.
    /// </summary>
    public static void Find<TMachine>(ShapingBuffer buffer, ReadOnlySpan<byte> categories, ReadOnlySpan<int> glyphAt)
        where TMachine : ITables
    {
        int state = TMachine.Start;
        int tokenStart = 0;
        int tokenEnd = 0;
        int act = 0;
        int position = 0;
        int end = categories.Length;
        int serial = 1;
        while (true)
        {
            int transition;
            if (position < end)
            {
                if (TMachine.FromStateActions[state] == TMachine.FromStateAction)
                {
                    tokenStart = position;
                }

                int keys = state * 2;
                int span = TMachine.KeySpans[state];
                int category = categories[position];
                int offset = span > 0 && TMachine.Keys[keys] <= category && category <= TMachine.Keys[keys + 1]
                    ? category - TMachine.Keys[keys]
                    : span;
                transition = TMachine.Indices[TMachine.IndexOffsets[state] + offset];
            }
            else if (position == end && TMachine.EofTransitions[state] > 0)
            {
                transition = TMachine.EofTransitions[state] - 1;
            }
            else
            {
                break;
            }

            state = TMachine.Targets[transition];
            int action = TMachine.Actions[transition];
            if (action != 0)
            {
                int kind = TMachine.ActionKinds[action];
                int type = TMachine.ActionTypes[action];
                switch (kind)
                {
                    case MarkEnd:
                        tokenEnd = position + 1;
                        if (TMachine.ActionActs[action] != 0)
                        {
                            act = TMachine.ActionActs[action];
                        }

                        break;

                    case FoundThrough:
                        tokenEnd = position + 1;
                        Mark(buffer, glyphAt, tokenStart, tokenEnd, type, TMachine.BrokenType, ref serial);
                        break;

                    case FoundBefore:
                        tokenEnd = position;
                        position--;
                        Mark(buffer, glyphAt, tokenStart, tokenEnd, type, TMachine.BrokenType, ref serial);
                        break;

                    case FoundToEnd:
                        position = tokenEnd - 1;
                        Mark(buffer, glyphAt, tokenStart, tokenEnd, type, TMachine.BrokenType, ref serial);
                        break;

                    case FoundByAct:
                        int actType = act < TMachine.ActTypes.Length ? TMachine.ActTypes[act] : NoAct;
                        if (actType != NoAct)
                        {
                            position = tokenEnd - 1;
                            Mark(buffer, glyphAt, tokenStart, tokenEnd, actType, TMachine.BrokenType,
                                ref serial);
                        }

                        break;

                    default:
                        break;
                }
            }

            if (TMachine.ToStateActions[state] == TMachine.ToStateAction)
            {
                tokenStart = 0;
            }

            position++;
            if (position > end)
            {
                break;
            }
        }
    }

    // found_syllable: the glyphs of the syllable numbered, the serial running 1 to 15.
    private static void Mark(ShapingBuffer buffer, ReadOnlySpan<int> glyphAt, int start, int end, int type,
        int brokenType, ref int serial)
    {
        GlyphInfo[] info = buffer.Info;
        byte syllable = (byte)((serial << 4) | type);
        for (int i = glyphAt[start]; i < glyphAt[end]; i++)
        {
            info[i].Syllable = syllable;
        }

        serial++;
        if (serial == 16)
        {
            serial = 1;
        }

        if (type == brokenType)
        {
            buffer.Scratch |= ScratchFlags.HasBrokenSyllable;
        }
    }

    /// <summary>
    /// A machine's tables as Ragel writes them, and what its actions do: static, so the walk made for each machine
    /// reads them at addresses it knows.
    /// </summary>
    internal interface ITables
    {
        static abstract ReadOnlySpan<byte> Keys { get; }

        static abstract ReadOnlySpan<byte> KeySpans { get; }

        static abstract ReadOnlySpan<ushort> IndexOffsets { get; }

        static abstract ReadOnlySpan<ushort> Indices { get; }

        static abstract ReadOnlySpan<ushort> Targets { get; }

        static abstract ReadOnlySpan<byte> Actions { get; }

        static abstract ReadOnlySpan<byte> ToStateActions { get; }

        static abstract ReadOnlySpan<byte> FromStateActions { get; }

        static abstract ReadOnlySpan<ushort> EofTransitions { get; }

        static abstract ReadOnlySpan<byte> ActionKinds { get; }

        static abstract ReadOnlySpan<byte> ActionTypes { get; }

        static abstract ReadOnlySpan<byte> ActionActs { get; }

        static abstract ReadOnlySpan<byte> ActTypes { get; }

        static abstract int Start { get; }

        static abstract int FromStateAction { get; }

        static abstract int ToStateAction { get; }

        static abstract int BrokenType { get; }
    }
}
