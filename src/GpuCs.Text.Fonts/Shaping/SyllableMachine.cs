namespace GpuCs.Text.Fonts;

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
    public static void Find(in Tables machine, ShapingBuffer buffer, ReadOnlySpan<byte> categories,
        ReadOnlySpan<int> glyphAt)
    {
        int state = machine.Start;
        int tokenStart = 0;
        int tokenEnd = 0;
        int act = 0;
        int p = 0;
        int end = categories.Length;
        int serial = 1;
        while (true)
        {
            int transition;
            if (p < end)
            {
                if (machine.FromStateActions[state] == machine.FromStateAction)
                {
                    tokenStart = p;
                }

                int keys = state * 2;
                int span = machine.KeySpans[state];
                int category = categories[p];
                int offset = span > 0 && machine.Keys[keys] <= category && category <= machine.Keys[keys + 1]
                    ? category - machine.Keys[keys]
                    : span;
                transition = machine.Indices[machine.IndexOffsets[state] + offset];
            }
            else if (p == end && machine.EofTransitions[state] > 0)
            {
                transition = machine.EofTransitions[state] - 1;
            }
            else
            {
                break;
            }

            state = machine.Targets[transition];
            int action = machine.Actions[transition];
            if (action != 0)
            {
                int kind = machine.ActionKinds[action];
                int type = machine.ActionTypes[action];
                switch (kind)
                {
                    case MarkEnd:
                        tokenEnd = p + 1;
                        if (machine.ActionActs[action] != 0)
                        {
                            act = machine.ActionActs[action];
                        }

                        break;

                    case FoundThrough:
                        tokenEnd = p + 1;
                        Mark(machine, buffer, glyphAt, tokenStart, tokenEnd, type, ref serial);
                        break;

                    case FoundBefore:
                        tokenEnd = p;
                        p--;
                        Mark(machine, buffer, glyphAt, tokenStart, tokenEnd, type, ref serial);
                        break;

                    case FoundToEnd:
                        p = tokenEnd - 1;
                        Mark(machine, buffer, glyphAt, tokenStart, tokenEnd, type, ref serial);
                        break;

                    case FoundByAct:
                        int actType = act < machine.ActTypes.Length ? machine.ActTypes[act] : NoAct;
                        if (actType != NoAct)
                        {
                            p = tokenEnd - 1;
                            Mark(machine, buffer, glyphAt, tokenStart, tokenEnd, actType, ref serial);
                        }

                        break;

                    default:
                        break;
                }
            }

            if (machine.ToStateActions[state] == machine.ToStateAction)
            {
                tokenStart = 0;
            }

            p++;
            if (p > end)
            {
                break;
            }
        }
    }

    // found_syllable: the glyphs of the syllable numbered, the serial running 1 to 15.
    private static void Mark(in Tables machine, ShapingBuffer buffer, ReadOnlySpan<int> glyphAt, int start, int end,
        int type, ref int serial)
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

        if (type == machine.BrokenType)
        {
            buffer.Scratch |= ScratchFlags.HasBrokenSyllable;
        }
    }

    /// <summary>A machine's tables as Ragel writes them, and what its actions do.</summary>
    internal readonly ref struct Tables(
        ReadOnlySpan<byte> keys, ReadOnlySpan<byte> keySpans, ReadOnlySpan<ushort> indexOffsets,
        ReadOnlySpan<ushort> indices, ReadOnlySpan<ushort> targets, ReadOnlySpan<byte> actions,
        ReadOnlySpan<byte> toStateActions, ReadOnlySpan<byte> fromStateActions, ReadOnlySpan<ushort> eofTransitions,
        ReadOnlySpan<byte> actionKinds, ReadOnlySpan<byte> actionTypes, ReadOnlySpan<byte> actionActs,
        ReadOnlySpan<byte> actTypes, int start, int fromStateAction, int toStateAction, int brokenType)
    {
        public readonly ReadOnlySpan<byte> Keys = keys;
        public readonly ReadOnlySpan<byte> KeySpans = keySpans;
        public readonly ReadOnlySpan<ushort> IndexOffsets = indexOffsets;
        public readonly ReadOnlySpan<ushort> Indices = indices;
        public readonly ReadOnlySpan<ushort> Targets = targets;
        public readonly ReadOnlySpan<byte> Actions = actions;
        public readonly ReadOnlySpan<byte> ToStateActions = toStateActions;
        public readonly ReadOnlySpan<byte> FromStateActions = fromStateActions;
        public readonly ReadOnlySpan<ushort> EofTransitions = eofTransitions;
        public readonly ReadOnlySpan<byte> ActionKinds = actionKinds;
        public readonly ReadOnlySpan<byte> ActionTypes = actionTypes;
        public readonly ReadOnlySpan<byte> ActionActs = actionActs;
        public readonly ReadOnlySpan<byte> ActTypes = actTypes;
        public readonly int Start = start;
        public readonly int FromStateAction = fromStateAction;
        public readonly int ToStateAction = toStateAction;
        public readonly int BrokenType = brokenType;
    }
}
