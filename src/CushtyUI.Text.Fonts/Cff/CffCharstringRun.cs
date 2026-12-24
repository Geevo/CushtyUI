// Follows FreeType 2.14.3's src/psaux/pshints.c, the Adobe engine's glyph path, and the operand stack of
// src/psaux/psstack.c (FreeType License; Adobe Systems Incorporated).

namespace CushtyUI.Text.Fonts.Cff;

/// <summary>Where a charstring or subroutine is read from: CF2_BufferRec, its bytes in the font file.</summary>
internal struct CffBuffer
{
    public long Start;
    public long Position;
    public long End;

    public readonly bool IsEnd => Position >= End;

    /// <summary>cf2_buf_readByte: the next byte, or 0 past the end, which FreeType doesn't count an error.</summary>
    public byte ReadByte(ReadOnlySpan<byte> file)
    {
        return Position < End && Position < file.Length ? file[(int)Position++] : (byte)0;
    }
}

/// <summary>
/// The operand stack of a charstring, CF2_Stack: each entry a whole number or a 16.16 one, as the operator
/// that pops it may care. Its errors are the interpreter's, recorded once.
/// </summary>
internal sealed class CffOperandStack
{
    private int[] _values = [];
    private bool[] _isInteger = [];
    private int _size;
    private CffInterpreter _font = null!;

    public int Count;

    public void Init(CffInterpreter font, int size)
    {
        _font = font;
        if (size > _values.Length)
        {
            _values = new int[size];
            _isInteger = new bool[size];
        }

        _size = size;
        Count = 0;
    }

    public void Clear()
    {
        Count = 0;
    }

    public void PushInt(int value)
    {
        if (Count == _size)
        {
            _font.SetError(FontError.InvalidOutline);
            return;
        }

        _values[Count] = value;
        _isInteger[Count] = true;
        Count++;
    }

    public void PushFixed(int value)
    {
        if (Count == _size)
        {
            _font.SetError(FontError.InvalidOutline);
            return;
        }

        _values[Count] = value;
        _isInteger[Count] = false;
        Count++;
    }

    /// <summary>cf2_stack_popInt: a whole number; a 16.16 one is an error.</summary>
    public int PopInt()
    {
        if (Count == 0)
        {
            _font.SetError(FontError.InvalidOutline);
            return 0;
        }

        if (!_isInteger[Count - 1])
        {
            _font.SetError(FontError.InvalidOutline);
            return 0;
        }

        Count--;
        return _values[Count];
    }

    /// <summary>cf2_stack_popFixed: a 16.16 number, a whole one converted.</summary>
    public int PopFixed()
    {
        if (Count == 0)
        {
            _font.SetError(FontError.InvalidOutline);
            return 0;
        }

        Count--;
        return _isInteger[Count] ? CffFixed.FromInt(_values[Count]) : _values[Count];
    }

    /// <summary>cf2_stack_getReal: an entry from the bottom, as 16.16.</summary>
    public int GetReal(uint index)
    {
        if (index >= (uint)Count)
        {
            _font.SetError(FontError.InvalidOutline);
            return 0;
        }

        return _isInteger[index] ? CffFixed.FromInt(_values[index]) : _values[index];
    }

    /// <summary>
    /// cf2_stack_setReal; FreeType allows the index just past the top, which on a full stack is past its end and
    /// is not written here.
    /// </summary>
    public void SetReal(uint index, int value)
    {
        if (index > (uint)Count)
        {
            _font.SetError(FontError.InvalidOutline);
            return;
        }

        if (index >= (uint)_size)
        {
            return;
        }

        _values[index] = value;
        _isInteger[index] = false;
    }

    /// <summary>cf2_stack_pop: the top entries dropped.</summary>
    public void Pop(uint count)
    {
        if (count > (uint)Count)
        {
            _font.SetError(FontError.InvalidOutline);
            return;
        }

        Count -= (int)count;
    }

    /// <summary>cf2_stack_roll: the top <paramref name="count"/> entries rotated by <paramref name="shift"/>.</summary>
    public void Roll(int count, int shift)
    {
        if (count < 2)
        {
            return;
        }

        if ((uint)count > (uint)Count)
        {
            _font.SetError(FontError.InvalidOutline);
            return;
        }

        shift = shift < 0 ? -(-shift % count) : shift % count;
        if (shift == 0)
        {
            return;
        }

        // As FreeType rolls them: from the bottom of the stack, not of the entries rolled.
        int startIndex = -1;
        int index = -1;
        int lastValue = 0;
        bool lastInteger = true;
        for (int i = 0; i < count; i++)
        {
            if (startIndex == index)
            {
                startIndex++;
                index = startIndex;
                lastValue = _values[index];
                lastInteger = _isInteger[index];
            }

            index += shift;
            if (index >= count)
            {
                index -= count;
            }
            else if (index < 0)
            {
                index += count;
            }

            int value = _values[index];
            bool integer = _isInteger[index];
            _values[index] = lastValue;
            _isInteger[index] = lastInteger;
            lastValue = value;
            lastInteger = integer;
        }
    }
}

/// <summary>
/// One run of the charstring interpreter, the state of cf2_interpT2CharString and its CF2_GlyphPathRec: the
/// operands, the subroutines called, the stem hints and mask, and the path whose points go to the outline
/// through the hint map. A seac's components each run inside the glyph's, so the interpreter keeps two.
/// The port builds no stem darkening, so the path's points are never offset, and so no element is joined to the
/// next by an intersection.
/// </summary>
internal sealed class CffCharstringRun
{
    // CF2_MAX_SUBR plus the charstring itself.
    public const int MaximumSubroutineDepth = 16;

    public CffInterpreter Font = null!;

    public readonly CffOperandStack Stack = new();
    public readonly CffBuffer[] Subroutines = new CffBuffer[MaximumSubroutineDepth + 1];
    public readonly CffStemHints HorizontalStems = new();
    public readonly CffStemHints VerticalStems = new();
    public readonly CffHintMask HintMask = new();
    public readonly CffHintMask TemporaryMask = new();
    public readonly CffHintMask CounterMask = new();
    public readonly CffHintMap HintMap = new();
    public readonly CffHintMap FirstHintMap = new();
    public readonly CffHintMap InitialHintMap = new();
    public readonly CffHintMap CounterHintMap = new();
    public readonly CffHintMoves HintMoves = new();
    public readonly int[] Storage = new int[32];

    private int _scaleX;
    private int _hintOriginY;
    private bool _pathIsOpen;
    private bool _pathIsClosing;
    private bool _moveIsPending;
    private bool _elementIsQueued;
    private (int X, int Y) _offsetStart0;
    private (int X, int Y) _currentCS;
    private (int X, int Y) _currentDS;
    private (int X, int Y) _start;
    private bool _previousIsCurve;
    private (int X, int Y) _previous1;
    private (int X, int Y) _previous2;
    private (int X, int Y) _previous3;

    /// <summary>The state cf2_interpT2CharString starts with, and cf2_glyphpath_init.</summary>
    public void Init(CffInterpreter font, int stackSize, int hintOriginY)
    {
        Font = font;
        Stack.Init(font, stackSize);
        HorizontalStems.Count = 0;
        VerticalStems.Count = 0;
        HintMask.Init();
        Array.Clear(Storage);
        int scaleY = font.ScaleY;
        InitialHintMap.Init(font.Hinted, scaleY, InitialHintMap);
        FirstHintMap.Init(font.Hinted, scaleY, InitialHintMap);
        HintMap.Init(font.Hinted, scaleY, InitialHintMap);
        _scaleX = font.ScaleX;
        _hintOriginY = hintOriginY;
        _moveIsPending = true;
        _pathIsOpen = false;
        _pathIsClosing = false;
        _elementIsQueued = false;
        _offsetStart0 = default;
        _currentCS = default;
        _currentDS = default;
        _start = default;
        _previousIsCurve = false;
        _previous1 = default;
        _previous2 = default;
        _previous3 = default;
    }

    // cf2_glyphpath_hintPoint: a point to device space, y through the hint map; the outer transform is the
    // identity and the translation 0 for every glyph FreeType loads this way.
    private (int X, int Y) HintPoint(CffHintMap map, (int X, int Y) point)
    {
        return (CffFixed.MulFix(_scaleX, point.X), map.Map(point.Y));
    }

    // cf2_glyphpath_pushPrevElem: the queued element to the outline, then a line to where the next starts if the
    // hint maps moved it; on closing, through the map the path began with.
    private void PushPreviousElement(CffHintMap map, (int X, int Y) next, bool close)
    {
        (int X, int Y) from = _currentDS;
        if (!_previousIsCurve)
        {
            (int X, int Y) to = HintPoint(close ? FirstHintMap : map, _previous1);
            if (from != to)
            {
                Font.LineTo(from, to);
                _currentDS = to;
            }
        }
        else
        {
            (int X, int Y) control1 = HintPoint(map, _previous1);
            (int X, int Y) control2 = HintPoint(map, _previous2);
            (int X, int Y) to = HintPoint(map, _previous3);
            Font.CubeTo(from, control1, control2, to);
            _currentDS = to;
        }

        (int X, int Y) joined = HintPoint(close ? FirstHintMap : map, next);
        if (joined != _currentDS)
        {
            Font.LineTo(_currentDS, joined);
            _currentDS = joined;
        }
    }

    // cf2_glyphpath_pushMove: the move to the first point of a path, a path with no moveto begun at its start.
    private void PushMove((int X, int Y) start)
    {
        if (!HintMap.IsValid)
        {
            MoveTo(_start.X, _start.Y);
        }

        (int X, int Y) point = HintPoint(HintMap, start);
        Font.MoveTo();
        _currentDS = point;
        _offsetStart0 = start;
    }

    /// <summary>cf2_glyphpath_moveTo: closes the open path and starts another, with the hint map rebuilt.</summary>
    public void MoveTo(int x, int y)
    {
        CloseOpenPath();
        _currentCS = (x, y);
        _start = (x, y);
        _moveIsPending = true;
        if (!HintMap.IsValid || HintMask.IsNew)
        {
            HintMap.Build(this, HintMask, _hintOriginY, false);
        }

        FirstHintMap.CopyFrom(HintMap);
    }

    /// <summary>cf2_glyphpath_lineTo: a line queued, a zero-length one dropped unless the hints changed.</summary>
    public void LineTo(int x, int y)
    {
        bool newHintMap = HintMask.IsNew && !_pathIsClosing;
        if (_currentCS.X == x && _currentCS.Y == y && !newHintMap)
        {
            return;
        }

        (int X, int Y) start = _currentCS;
        if (_moveIsPending)
        {
            PushMove(start);
            _moveIsPending = false;
            _pathIsOpen = true;
        }

        if (_elementIsQueued)
        {
            PushPreviousElement(HintMap, start, false);
        }

        _elementIsQueued = true;
        _previousIsCurve = false;
        _previous1 = (x, y);
        if (newHintMap)
        {
            HintMap.Build(this, HintMask, _hintOriginY, false);
        }

        _currentCS = (x, y);
    }

    /// <summary>cf2_glyphpath_curveTo: a cubic queued.</summary>
    public void CurveTo(int x1, int y1, int x2, int y2, int x3, int y3)
    {
        (int X, int Y) start = _currentCS;
        if (_moveIsPending)
        {
            PushMove(start);
            _moveIsPending = false;
            _pathIsOpen = true;
        }

        if (_elementIsQueued)
        {
            PushPreviousElement(HintMap, start, false);
        }

        _elementIsQueued = true;
        _previousIsCurve = true;
        _previous1 = (x1, y1);
        _previous2 = (x2, y2);
        _previous3 = (x3, y3);
        if (HintMask.IsNew)
        {
            HintMap.Build(this, HintMask, _hintOriginY, false);
        }

        _currentCS = (x3, y3);
    }

    /// <summary>cf2_glyphpath_closeOpenPath: a line back to the start, and the last element out.</summary>
    public void CloseOpenPath()
    {
        if (!_pathIsOpen)
        {
            return;
        }

        _pathIsClosing = true;
        LineTo(_start.X, _start.Y);
        if (_elementIsQueued)
        {
            PushPreviousElement(HintMap, _offsetStart0, true);
        }

        _moveIsPending = true;
        _pathIsOpen = false;
        _pathIsClosing = false;
        _elementIsQueued = false;
    }
}
