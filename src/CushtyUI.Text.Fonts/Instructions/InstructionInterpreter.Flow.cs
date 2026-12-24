namespace CushtyUI.Text.Fonts;

/// <summary>The instructions that branch, call, define and push, and those that read and write the tables.</summary>
internal sealed partial class InstructionInterpreter
{
    // Moves to the next opcode without running the one here, for IF, ELSE and the definitions: false, and the error
    // set, past the end of the program.
    private bool SkipInstruction()
    {
        _position += _length;
        if (--WorkBudget < 0)
        {
            _error = InstructionError.ExecutionTooLong;
            return false;
        }

        if (_position < _codeSize)
        {
            _opcode = _code[_position];
            _length = InstructionTables.Lengths[_opcode];
            if (_length < 0)
            {
                if (_position + 1 >= _codeSize)
                {
                    _error = InstructionError.CodeOverflow;
                    return false;
                }

                _length = 2 - (_length * _code[_position + 1]);
            }

            return true;
        }

        _error = InstructionError.CodeOverflow;
        return false;
    }

    // IF: on a false condition, skips to the ELSE or EIF that matches.
    private void If()
    {
        if (Argument(0) != 0)
        {
            return;
        }

        int depth = 1;
        bool found = false;
        do
        {
            if (!SkipInstruction())
            {
                return;
            }

            switch (_opcode)
            {
                case 0x58:
                    depth++;
                    break;
                case 0x1B:
                    found = depth == 1;
                    break;
                case 0x59:
                    depth--;
                    found = depth == 0;
                    break;
            }
        }
        while (!found);
    }

    // ELSE, reached at the end of an IF's true branch: skips to the EIF that matches.
    private void Else()
    {
        int depth = 1;
        do
        {
            if (!SkipInstruction())
            {
                return;
            }

            if (_opcode == 0x58)
            {
                depth++;
            }
            else if (_opcode == 0x59)
            {
                depth--;
            }
        }
        while (depth != 0);
    }

    // JMPR, and JROT and JROF when they jump: by an offset from this instruction, inside the function that runs.
    private void JumpRelative()
    {
        int offset = Argument(0);
        if (offset == 0 && _arguments == 0)
        {
            _error = InstructionError.BadArgument;
            return;
        }

        _position = unchecked(_position + offset);
        if (_position < 0 || (_callTop > 0 && _position > EndOf(_calls[_callTop - 1])))
        {
            _error = InstructionError.BadArgument;
            return;
        }

        _length = 0;
        if (offset < 0 && ++_backwardJumps > _backwardJumpLimit)
        {
            _error = InstructionError.ExecutionTooLong;
        }
    }

    private int EndOf(in CallRecord call) =>
        call.Instruction ? _instructionDefinitions[call.Definition].End : _functions[call.Definition].End;

    private int StartOf(in CallRecord call) =>
        call.Instruction ? _instructionDefinitions[call.Definition].Start : _functions[call.Definition].Start;

    private bool GoToRange(int range, int position)
    {
        if (range < FontRange || range > GlyphRange)
        {
            _error = InstructionError.BadArgument;
            return false;
        }

        if (!_rangeSet[range])
        {
            _error = InstructionError.InvalidCodeRange;
            return false;
        }

        // The last instruction of a program may be a call, which returns to just past its end.
        if (position > _rangeLengths[range])
        {
            _error = InstructionError.CodeOverflow;
            return false;
        }

        _code = _ranges[range];
        _codeSize = _rangeLengths[range];
        _position = position;
        _length = 0;
        _currentRange = range;
        return true;
    }

    // FDEF: records where the function's body is, in the font or control value program only, and skips it.
    private void DefineFunction()
    {
        if (_initialRange == GlyphRange)
        {
            _error = InstructionError.DefinitionInGlyphProgram;
            return;
        }

        // A font may define a function again; it takes the record it had.
        uint number = unchecked((uint)Argument(0));
        int record = 0;
        while (record < _functionCount && (uint)_functions[record].Opcode != number)
        {
            record++;
        }

        if (record == _functionCount)
        {
            if (_functionCount >= _functions.Length)
            {
                _error = InstructionError.TooManyFunctionDefinitions;
                return;
            }

            _functionCount++;
        }

        if (number > 0xFFFF)
        {
            _error = InstructionError.TooManyFunctionDefinitions;
            return;
        }

        ref Definition definition = ref _functions[record];
        definition.Range = _currentRange;
        definition.Opcode = (int)number;
        definition.Start = _position + 1;
        definition.Active = true;
        _maximumFunction = Math.Max(_maximumFunction, (int)number);
        SkipDefinition(ref definition);
    }

    // IDEF: as FDEF, for an opcode the specification leaves undefined.
    private void DefineInstruction()
    {
        if (_initialRange == GlyphRange)
        {
            _error = InstructionError.DefinitionInGlyphProgram;
            return;
        }

        int opcode = Argument(0);
        int record = 0;
        while (record < _instructionDefinitionCount && _instructionDefinitions[record].Opcode != opcode)
        {
            record++;
        }

        if (record == _instructionDefinitionCount)
        {
            if (_instructionDefinitionCount >= _instructionDefinitions.Length)
            {
                _error = InstructionError.TooManyInstructionDefinitions;
                return;
            }

            _instructionDefinitionCount++;
        }

        if (opcode < 0 || opcode > 0xFF)
        {
            _error = InstructionError.TooManyInstructionDefinitions;
            return;
        }

        ref Definition definition = ref _instructionDefinitions[record];
        definition.Opcode = opcode;
        definition.Start = _position + 1;
        definition.Range = _currentRange;
        definition.Active = true;
        _maximumInstruction = Math.Max(_maximumInstruction, opcode);
        SkipDefinition(ref definition);
    }

    // Skips a definition's body to its ENDF; a definition inside one is an error.
    private void SkipDefinition(ref Definition definition)
    {
        while (SkipInstruction())
        {
            switch (_opcode)
            {
                case 0x89:
                case 0x2C:
                    _error = InstructionError.NestedDefinitions;
                    return;
                case 0x2D:
                    definition.End = _position;
                    return;
            }
        }
    }

    // ENDF: runs the body again for a LOOPCALL with more to go, else returns to the caller.
    private void EndFunction()
    {
        if (_callTop <= 0)
        {
            _error = InstructionError.EndFunctionOutsideCall;
            return;
        }

        _callTop--;
        ref CallRecord call = ref _calls[_callTop];
        call.Count--;
        if (call.Count > 0)
        {
            _callTop++;
            _position = StartOf(call);
            _length = 0;
        }
        else
        {
            GoToRange(call.CallerRange, call.CallerPosition);
        }
    }

    // The function numbered so: where the numbers run from 0 in order, as nearly every font's do, the record of the
    // same index; else the one with the number. -1 where there's none or it isn't active.
    private int FindFunction(uint number)
    {
        if (number > (uint)_maximumFunction)
        {
            return -1;
        }

        int found = (int)number;
        if (_maximumFunction + 1 != _functionCount || (uint)_functions[found].Opcode != number)
        {
            found = 0;
            while (found < _functionCount && (uint)_functions[found].Opcode != number)
            {
                found++;
            }

            if (found == _functionCount)
            {
                return -1;
            }
        }

        return _functions[found].Active ? found : -1;
    }

    // CALL.
    private void Call()
    {
        int function = FindFunction(unchecked((uint)Argument(0)));
        if (function < 0)
        {
            _error = InstructionError.InvalidReference;
            return;
        }

        if (_callTop >= CallDepth)
        {
            _error = InstructionError.StackOverflow;
            return;
        }

        _calls[_callTop++] = new CallRecord
        {
            CallerRange = _currentRange,
            CallerPosition = _position + 1,
            Count = 1,
            Definition = function,
        };
        Definition definition = _functions[function];
        GoToRange(definition.Range, definition.Start);
    }

    // LOOPCALL: the function, Argument(0) times.
    private void LoopCall()
    {
        int function = FindFunction(unchecked((uint)Argument(1)));
        if (function < 0)
        {
            _error = InstructionError.InvalidReference;
            return;
        }

        if (_callTop >= CallDepth)
        {
            _error = InstructionError.StackOverflow;
            return;
        }

        int count = Argument(0);
        if (count <= 0)
        {
            return;
        }

        _calls[_callTop++] = new CallRecord
        {
            CallerRange = _currentRange,
            CallerPosition = _position + 1,
            Count = count,
            Definition = function,
        };
        Definition definition = _functions[function];
        GoToRange(definition.Range, definition.Start);
        _loopCalls = (int)Math.Min((long)_loopCalls + count, int.MaxValue);
        if (_loopCalls > _loopCallLimit)
        {
            _error = InstructionError.ExecutionTooLong;
        }
    }

    // An opcode the specification doesn't define: the instruction the font defined for it with IDEF, if any.
    private void CallInstructionDefinition()
    {
        for (int record = 0; record < _instructionDefinitionCount; record++)
        {
            Definition definition = _instructionDefinitions[record];
            if ((byte)definition.Opcode == _opcode && definition.Active)
            {
                if (_callTop >= CallDepth)
                {
                    _error = InstructionError.StackOverflow;
                    return;
                }

                _calls[_callTop++] = new CallRecord
                {
                    CallerRange = _currentRange,
                    CallerPosition = _position + 1,
                    Count = 1,
                    Definition = record,
                    Instruction = true,
                };
                // The opcode's own pops and pushes don't apply: the definition's instructions do the stack's work.
                _newTop = _top;
                GoToRange(definition.Range, definition.Start);
                return;
            }
        }

        _error = InstructionError.InvalidOpcode;
    }

    // NPUSHB, NPUSHW, PUSHB and PUSHW: values from the program, a count of them first for the N forms.
    private void PushFromProgram(bool words, int count)
    {
        int position = _position;
        bool counted = count < 0;
        if (counted)
        {
            if (++position >= _codeSize)
            {
                _error = InstructionError.CodeOverflow;
                return;
            }

            count = _code[position];
        }

        int bytes = words ? 2 * count : count;
        if (position + bytes >= _codeSize)
        {
            _error = InstructionError.CodeOverflow;
            return;
        }

        if ((uint)count >= (uint)(_stackSize + 1 - _top))
        {
            _error = InstructionError.StackOverflow;
            return;
        }

        Span<int> values = _stack.AsSpan(_arguments, count);
        ReadOnlySpan<byte> code = _code.AsSpan(position + 1, bytes);
        if (words)
        {
            for (int value = 0; value < values.Length; value++)
            {
                values[value] = (short)((code[2 * value] << 8) | code[(2 * value) + 1]);
            }
        }
        else
        {
            for (int value = 0; value < values.Length; value++)
            {
                values[value] = code[value];
            }
        }

        if (counted)
        {
            _newTop += count;
            _position = position + bytes;
        }
        else
        {
            _position = position + bytes;
            _length = 1;
        }
    }

    // CINDEX: copies the element that many down to the top.
    private void CopyIndexed()
    {
        int index = Argument(0);
        Argument(0) = index <= 0 || index > _arguments ? 0 : _stack[_arguments - index];
    }

    // MINDEX: moves the element that many down to the top.
    private void MoveIndexed()
    {
        int index = Argument(0);
        if (index <= 0 || index > _arguments)
        {
            return;
        }

        WorkBudget -= index;
        int moved = _stack[_arguments - index];
        _stack.AsSpan(_arguments - index + 1, index - 1).CopyTo(_stack.AsSpan(_arguments - index));
        _stack[_arguments - 1] = moved;
    }

    // SLOOP: how many points the next looping instruction takes, at most 65535.
    private void SetLoop()
    {
        if (Argument(0) < 0)
        {
            _error = InstructionError.BadArgument;
            return;
        }

        _state.Loop = Math.Min(Argument(0), 0xFFFF);
    }

    // SDS.
    private void SetDeltaShift()
    {
        if ((uint)Argument(0) > 6)
        {
            _error = InstructionError.BadArgument;
            return;
        }

        _state.DeltaShift = Argument(0);
    }

    // DIV: 26.6 over 26.6, truncated.
    private void Divide()
    {
        if (Argument(1) == 0)
        {
            _error = InstructionError.DivideByZero;
            return;
        }

        Argument(0) = InstructionMath.MulDivTruncated(Argument(0), 64, Argument(1));
    }

    // RS: a storage location, 0 past the area.
    private void ReadStorage()
    {
        uint location = unchecked((uint)Argument(0));
        Argument(0) = location < (uint)_storage.Length ? _storage[location] : 0;
    }

    // WS: a glyph program writes to the glyph's copy of the storage area.
    private void WriteStorage()
    {
        uint location = unchecked((uint)Argument(0));
        if (location >= (uint)_storage.Length)
        {
            return;
        }

        if (_initialRange == GlyphRange && _storage != _glyphStorage)
        {
            _sizeStorage.CopyTo(_glyphStorage, 0);
            _storage = _glyphStorage;
        }

        _storage[location] = Argument(1);
    }

    // RCVT: a control value, 0 past the table.
    private void ReadControlValue()
    {
        uint entry = unchecked((uint)Argument(0));
        Argument(0) = entry < (uint)_controlValues.Length ? _controlValues[entry] : 0;
    }

    // WCVTP: a value in pixels, to the glyph's copy of the control values in a glyph program.
    private void WriteControlValueInPixels()
    {
        uint entry = unchecked((uint)Argument(0));
        if (entry < (uint)_controlValues.Length)
        {
            WritableControlValues()[entry] = Argument(1);
        }
    }

    // WCVTF: a value in font units, scaled. It writes where the control values are read from, without taking a copy
    // for the glyph, as the rasterisers fonts are tested on do.
    private void WriteControlValueInFontUnits()
    {
        uint entry = unchecked((uint)Argument(0));
        if (entry < (uint)_controlValues.Length)
        {
            _controlValues[entry] = InstructionMath.MulFix(Argument(1), Scale);
        }
    }

    private int[] WritableControlValues()
    {
        if (_initialRange == GlyphRange && _controlValues != _glyphControlValues)
        {
            _sizeControlValues.CopyTo(_glyphControlValues, 0);
            _controlValues = _glyphControlValues;
        }

        return _controlValues;
    }

    // DELTAC1 to 3: control values moved at the pixel sizes each names.
    private void DeltaControlValues()
    {
        int count = DeltaCount();
        int band = DeltaBand(_opcode - 0x73);
        int step = 1 << (6 - _state.DeltaShift);
        for (int pair = 0; pair < count; pair++)
        {
            uint entry = unchecked((uint)_stack[--_arguments]);
            int exception = _stack[--_arguments];
            if (band < 0 || entry >= (uint)_controlValues.Length || (exception & 0xF0) != band)
            {
                continue;
            }

            int controlValues = WritableControlValues()[entry];
            WritableControlValues()[entry] = unchecked(controlValues + DeltaAmount(exception, step));
        }
    }

    // How many pairs a delta instruction takes: Argument(0), or as many as the stack has.
    private int DeltaCount()
    {
        int count = Argument(0);
        if (count < 0 || count > _newTop / 2)
        {
            count = _newTop / 2;
        }

        _newTop -= 2 * count;
        return count;
    }

    // The pixel size a delta instruction's exceptions apply at, its bits as they stand in an exception's high
    // nibble; -1 for a size outside the instruction's 16.
    private int DeltaBand(int instruction)
    {
        int size = PixelsPerEm - _state.DeltaBase - (16 * instruction);
        return (size & ~0xF) != 0 ? -1 : size << 4;
    }

    // An exception's step count, -8 to 8 without 0, in 26.6.
    private static int DeltaAmount(int exception, int step)
    {
        int steps = (exception & 0xF) - 8;
        if (steps >= 0)
        {
            steps++;
        }

        return steps * step;
    }

    // INSTCTRL: in the control value program, sets a selector's bit; in a glyph program, selector 3 turns backward
    // compatibility off or on for the glyph.
    private void InstructionControl()
    {
        uint selector = unchecked((uint)Argument(1));
        uint value = unchecked((uint)Argument(0));
        if (selector < 1 || selector > 3)
        {
            return;
        }

        uint flag = 1U << (int)(selector - 1);
        if (value != 0 && value != flag)
        {
            return;
        }

        if (_initialRange == ControlRange)
        {
            _state.InstructControl = (byte)((_state.InstructControl & ~(int)flag) | (int)value);
        }
        else if (_initialRange == GlyphRange && selector == 3)
        {
            BackwardCompatibility = (int)(value & 4) ^ 4;
        }
    }

    // SCANCTRL: whether to control drop-outs, by size; this rasteriser never rotates or stretches a glyph.
    private void ScanControl()
    {
        int value = Argument(0);
        int threshold = value & 0xFF;
        if (threshold == 0xFF)
        {
            _state.ScanControl = true;
            return;
        }

        if (threshold == 0)
        {
            _state.ScanControl = false;
            return;
        }

        if ((value & 0x100) != 0 && PixelsPerEm <= threshold)
        {
            _state.ScanControl = true;
        }

        if ((value & 0x800) != 0 && PixelsPerEm > threshold)
        {
            _state.ScanControl = false;
        }
    }

    // GETINFO: version 40 of the rasteriser, grayscale with subpixel positioning and symmetric smoothing, a
    // variable font where it is one.
    private void GetInformation()
    {
        const int Version = 40;
        int selector = Argument(0);
        int result = 0;
        if ((selector & 1) != 0)
        {
            result = Version;
        }

        if ((selector & 8) != 0 && VariationCoordinates is not null)
        {
            result |= 1 << 10;
        }

        if ((selector & 64) != 0)
        {
            result |= 1 << 13;
        }

        if ((selector & 1024) != 0)
        {
            result |= 1 << 17;
        }

        if ((selector & 2048) != 0)
        {
            result |= 1 << 18;
        }

        if ((selector & 4096) != 0)
        {
            result |= 1 << 19;
        }

        Argument(0) = result;
    }

    // GETVARIATION: each axis's normalised coordinate.
    private void GetVariation()
    {
        int[] coordinates = VariationCoordinates!;
        if ((uint)coordinates.Length >= (uint)(_stackSize + 1 - _top))
        {
            _error = InstructionError.StackOverflow;
            return;
        }

        coordinates.CopyTo(_stack.AsSpan(_arguments, coordinates.Length));
        _newTop += coordinates.Length;
    }
}
