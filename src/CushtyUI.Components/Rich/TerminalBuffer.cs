namespace CushtyUI.Text;

/// <summary>How a terminal cell's text is drawn, as SGR sets it.</summary>
[Flags]
public enum TerminalAttributes : byte
{
    /// <summary>Ordinary text.</summary>
    None = 0,
    /// <summary>Heavier.</summary>
    Bold = 1,
    /// <summary>Paler.</summary>
    Faint = 2,
    /// <summary>Leaning.</summary>
    Italic = 4,
    /// <summary>With a line under it.</summary>
    Underline = 8,
    /// <summary>Its text and background colours swapped.</summary>
    Inverse = 16,
    /// <summary>With a line through it.</summary>
    Strikethrough = 32,
    /// <summary>Not shown, but still there to copy.</summary>
    Hidden = 64,
}

/// <summary>
/// A colour as a terminal program names it: the terminal's own (foreground or background), one of the 256 of its
/// palette, or red, green and blue.
/// </summary>
public readonly record struct TerminalColor(uint Value)
{
    private const uint PaletteKind = 0x1000000;
    private const uint RgbKind = 0x2000000;

    /// <summary>The terminal's own colour, for text or for its background.</summary>
    public static TerminalColor Default => default;

    /// <summary>One of the palette's 256 colours, from 0: the first 16 are the named ones.</summary>
    public static TerminalColor Palette(int index) => new(PaletteKind | (uint)(index & 0xff));

    /// <summary>A colour by its red, green and blue, 0 to 255 each.</summary>
    public static TerminalColor Rgb(int red, int green, int blue) =>
        new(RgbKind | (uint)((red & 0xff) << 16 | (green & 0xff) << 8 | (blue & 0xff)));

    /// <summary>It's the terminal's own colour.</summary>
    public bool IsDefault => Value == 0;

    /// <summary>It's one of the palette's: <see cref="Index"/> says which.</summary>
    public bool IsPalette => (Value & PaletteKind) != 0;

    /// <summary>It's red, green and blue: <see cref="Index"/> is 0xRRGGBB.</summary>
    public bool IsRgb => (Value & RgbKind) != 0;

    /// <summary>The palette index, or the 0xRRGGBB value.</summary>
    public int Index => (int)(Value & 0xffffff);
}

/// <summary>A cell's colours and attributes.</summary>
public readonly record struct TerminalStyle(
    TerminalColor Foreground,
    TerminalColor Background,
    TerminalAttributes Attributes)
{
    /// <summary>Drawn as a blank on the terminal's background: nothing to keep at a line's end.</summary>
    public bool IsPlain =>
        Background.IsDefault && (Attributes & (TerminalAttributes.Inverse | TerminalAttributes.Underline)) == 0;
}

/// <summary>
/// What a terminal shows: the output of a program read as VT100 and xterm escape sequences into a grid of cells, with
/// the lines that scrolled off its top kept for scrolling back. It reads text, carriage returns, line feeds,
/// backspaces and tabs; SGR (bold, faint, italic, underline, inverse, strikethrough, the 16 colours, the 256 and
/// RGB); cursor moves, erasing in the line and the screen, inserting and deleting characters and lines, a scroll
/// region, saving the cursor, the alternate screen and showing or hiding the cursor. Window titles and other OSC
/// strings are read and left out. A character is one cell: wide characters take one, and one past U+FFFF two, its
/// UTF-16 halves, which wrap together.
/// </summary>
public sealed class TerminalBuffer
{
    private sealed class Line(int columns)
    {
        public char[] Chars = new char[columns];
        public TerminalStyle[] Styles = new TerminalStyle[columns];
        public int Length;

        public void Clear()
        {
            Length = 0;
        }

        public void Fit(int columns)
        {
            if (Chars.Length >= columns)
            {
                return;
            }

            Array.Resize(ref Chars, columns);
            Array.Resize(ref Styles, columns);
        }
    }

    private enum State : byte
    {
        Text,
        Escape,
        Csi,
        Osc,
        OscEscape,
        Charset,
    }

    private readonly int _scrollback;

    // A character past U+FFFF in a buffer one column wide was written as U+FFFD: its second half is left out.
    private bool _dropLowSurrogate;

    // The main screen's lines, scrollback first, as a ring: _start is the oldest, _count of them.
    private Line[] _lines;
    private int _start;
    private int _count;

    // The alternate screen, while a full-screen program has it.
    private Line[]? _alternate;
    private int _savedColumn;
    private int _savedRow;
    private TerminalStyle _savedStyle;
    private int _mainSavedColumn;
    private int _mainSavedRow;

    private State _state;
    private readonly int[] _params = new int[16];
    private int _paramCount;
    private bool _private;
    private bool _hasParam;
    private bool _wrapPending;
    private int _top;
    private int _bottom;
    private TerminalStyle _style;

    /// <summary>
    /// An empty screen of this size, which keeps up to <paramref name="scrollback"/> lines that scroll off its top.
    /// </summary>
    public TerminalBuffer(int columns = 80, int rows = 24, int scrollback = 5000)
    {
        Columns = Math.Max(1, columns);
        Rows = Math.Max(1, rows);
        _scrollback = Math.Max(0, scrollback);
        _lines = new Line[Rows + _scrollback];
        for (int i = 0; i < Rows; i++)
        {
            _lines[i] = new Line(Columns);
        }

        _count = Rows;
        _bottom = Rows - 1;
    }

    /// <summary>How many cells across the screen is.</summary>
    public int Columns { get; private set; }

    /// <summary>How many lines high the screen is, without the scrollback.</summary>
    public int Rows { get; private set; }

    /// <summary>The cursor's column, from 0.</summary>
    public int CursorColumn { get; private set; }

    /// <summary>The cursor's row on the screen, from 0.</summary>
    public int CursorRow { get; private set; }

    /// <summary>Whether the program shows the cursor.</summary>
    public bool CursorVisible { get; private set; } = true;

    /// <summary>A full-screen program has the alternate screen: there's no scrollback while it does.</summary>
    public bool AlternateScreen => _alternate != null;

    /// <summary>The program asked for the arrow keys as ESC O A rather than ESC [ A (DECCKM).</summary>
    public bool ApplicationCursorKeys { get; private set; }

    /// <summary>The program wants pasted text between ESC [ 200 ~ and ESC [ 201 ~.</summary>
    public bool BracketedPaste { get; private set; }

    /// <summary>Changes each time something written changes what's shown.</summary>
    public int Version { get; private set; }

    /// <summary>Lines dropped from the top of the scrollback so far: a line's number less this is its index.</summary>
    public long Dropped { get; private set; }

    /// <summary>The lines there are to show: the scrollback and the screen, or the alternate screen alone.</summary>
    public int LineCount => _alternate?.Length ?? _count;

    /// <summary>The index of the screen's first line among <see cref="LineCount"/>.</summary>
    public int ScreenStart => LineCount - Rows;

    /// <summary>A line's characters, up to its last written cell.</summary>
    public ReadOnlySpan<char> LineText(int line)
    {
        Line row = LineAt(line);
        return row.Chars.AsSpan(0, row.Length);
    }

    /// <summary>A line's cells' styles, as many as <see cref="LineText"/> has characters.</summary>
    public ReadOnlySpan<TerminalStyle> LineStyles(int line)
    {
        Line row = LineAt(line);
        return row.Styles.AsSpan(0, row.Length);
    }

    /// <summary>The whole of a line as text, for tests and copying.</summary>
    public string LineString(int line) => new(LineText(line));

    private Line LineAt(int line)
    {
        if (_alternate != null)
        {
            return _alternate[line];
        }

        return _lines[(_start + line) % _lines.Length];
    }

    private Line Screen(int row) => LineAt(ScreenStart + row);

    /// <summary>Forgets the scrollback and blanks the screen, the cursor going to its top left.</summary>
    public void Clear()
    {
        if (_alternate == null)
        {
            Dropped += _count - Rows;
            _start = (_start + _count - Rows) % _lines.Length;
            _count = Rows;
        }

        for (int row = 0; row < Rows; row++)
        {
            Screen(row).Clear();
        }

        CursorColumn = 0;
        CursorRow = 0;
        _wrapPending = false;
        Version++;
    }

    /// <summary>
    /// Makes the screen <paramref name="columns"/> by <paramref name="rows"/>: lines keep their text (a line longer
    /// than the width is cut where it's drawn, not wrapped again), and a shorter screen keeps its bottom lines, the
    /// ones above going into the scrollback.
    /// </summary>
    public void Resize(int columns, int rows)
    {
        columns = Math.Max(1, columns);
        rows = Math.Max(1, rows);
        if (columns == Columns && rows == Rows)
        {
            return;
        }

        if (_alternate != null)
        {
            var screen = new Line[rows];
            int keep = Math.Min(rows, _alternate.Length);
            for (int i = 0; i < rows; i++)
            {
                screen[i] = i < keep ? _alternate[_alternate.Length - keep + i] : new Line(columns);
            }

            CursorRow = Math.Clamp(CursorRow - (_alternate.Length - keep), 0, rows - 1);
            _alternate = screen;
        }
        // The main screen's ring grows to hold the new height; a taller screen takes lines back from the scrollback,
        // or adds blank ones under the last.
        int capacity = rows + _scrollback;
        if (capacity != _lines.Length)
        {
            var ring = new Line[capacity];
            int keep = Math.Min(_count, capacity);
            for (int i = 0; i < keep; i++)
            {
                ring[i] = _lines[(_start + _count - keep + i) % _lines.Length];
            }

            Dropped += _count - keep;
            _lines = ring;
            _start = 0;
            _count = keep;
        }

        // The main screen takes the new size under the alternate one too, so it's whole when the program leaves:
        // its cursor, kept aside meanwhile, stays on its line, and lines under it go when the screen is shorter.
        int mainRow = _alternate == null ? CursorRow : _mainSavedRow;
        int cursorLine = _count - Rows + mainRow;
        int below = _count - 1 - cursorLine;
        int cut = Math.Min(below, Math.Max(0, Rows - rows));
        _count -= cut;
        while (_count < rows)
        {
            _lines[(_start + _count) % _lines.Length] = new Line(columns);
            _count++;
        }

        mainRow = Math.Clamp(cursorLine - (_count - rows), 0, rows - 1);
        if (_alternate == null)
        {
            CursorRow = mainRow;
        }
        else
        {
            _mainSavedRow = mainRow;
        }

        Columns = columns;
        Rows = rows;
        for (int i = 0; i < _count; i++)
        {
            _lines[(_start + i) % _lines.Length].Fit(columns);
        }

        foreach (Line line in _alternate ?? [])
        {
            line.Fit(columns);
        }

        CursorColumn = Math.Min(CursorColumn, columns - 1);
        _top = 0;
        _bottom = rows - 1;
        _wrapPending = false;
        Version++;
    }

    /// <summary>Reads a program's output.</summary>
    public void Write(ReadOnlySpan<char> data)
    {
        foreach (char character in data)
        {
            Read(character);
        }

        Version++;
    }

    private void Read(char character)
    {
        switch (_state)
        {
            case State.Text:
                Text(character);
                break;
            case State.Escape:
                Escape(character);
                break;
            case State.Csi:
                Csi(character);
                break;
            case State.Osc:
                if (character == '\a')
                {
                    _state = State.Text;
                }
                else if (character == '\x1b')
                {
                    _state = State.OscEscape;
                }

                break;
            case State.OscEscape:
                _state = character == '\\' ? State.Text : State.Osc;
                break;
            case State.Charset:
                _state = State.Text;
                break;
        }
    }

    private void Text(char character)
    {
        switch (character)
        {
            case '\x1b':
                _state = State.Escape;
                return;
            case '\r':
                CursorColumn = 0;
                _wrapPending = false;
                return;
            case '\n':
            case '\v':
            case '\f':
                LineFeed();
                return;
            case '\b':
                if (CursorColumn > 0)
                {
                    CursorColumn--;
                }

                _wrapPending = false;
                return;
            case '\t':
                CursorColumn = Math.Min(Columns - 1, (CursorColumn / 8 + 1) * 8);
                return;
            case '\a':
            case '\0':
            case '\x0e':
            case '\x0f':
                return;
        }

        if (character < ' ' || character == '\x7f')
        {
            return;
        }

        Put(character);
    }

    private void Put(char character)
    {
        // A character past U+FFFF is two UTF-16 halves in two cells, kept on one line: one that would start in the
        // last column wraps whole, a blank left where it would have begun. A line one column wide holds neither half.
        if (char.IsHighSurrogate(character) && !_wrapPending && CursorColumn == Columns - 1)
        {
            if (Columns == 1)
            {
                Put('\uFFFD');
                _dropLowSurrogate = true;
                return;
            }

            Put(' ');
        }
        else if (char.IsLowSurrogate(character) && _dropLowSurrogate)
        {
            _dropLowSurrogate = false;
            return;
        }

        _dropLowSurrogate = false;
        if (_wrapPending)
        {
            CursorColumn = 0;
            LineFeed();
        }

        Line line = Screen(CursorRow);
        Pad(line, CursorColumn);
        line.Chars[CursorColumn] = character;
        line.Styles[CursorColumn] = _style;
        line.Length = Math.Max(line.Length, CursorColumn + 1);

        // Written over half of a pair, the other half goes too; a first half waits for its second, written next.
        Mend(line, CursorColumn);
        if (!char.IsHighSurrogate(character))
        {
            Mend(line, CursorColumn + 1);
        }

        if (CursorColumn == Columns - 1)
        {
            _wrapPending = true;
        }
        else
        {
            CursorColumn++;
        }
    }

    // Where a line's cells are cut at a column (written, erased, deleted or moved up to it), a pair's half left on one
    // side without the other on the next becomes a blank, so a line is always text an encoding can hold.
    private static void Mend(Line line, int column)
    {
        if (column > 0 && column <= line.Length && char.IsHighSurrogate(line.Chars[column - 1])
            && (column == line.Length || !char.IsLowSurrogate(line.Chars[column])))
        {
            line.Chars[column - 1] = ' ';
        }

        if (column < line.Length && char.IsLowSurrogate(line.Chars[column])
            && (column == 0 || !char.IsHighSurrogate(line.Chars[column - 1])))
        {
            line.Chars[column] = ' ';
        }
    }

    // Fills a line with blanks up to a column, so text written past its end has spaces before it.
    private static void Pad(Line line, int column)
    {
        for (int i = line.Length; i < column; i++)
        {
            line.Chars[i] = ' ';
            line.Styles[i] = default;
        }

        if (line.Length < column)
        {
            line.Length = column;
        }
    }

    private void LineFeed()
    {
        _wrapPending = false;
        if (CursorRow == _bottom)
        {
            ScrollUp(1);
        }
        else if (CursorRow < Rows - 1)
        {
            CursorRow++;
        }
    }

    // Lines move up inside the scroll region; on the main screen with the region the whole screen, the top one goes
    // into the scrollback.
    private void ScrollUp(int lines, bool scrollback = true)
    {
        for (int step = 0; step < lines; step++)
        {
            if (scrollback && _alternate == null && _top == 0 && _bottom == Rows - 1)
            {
                if (_count < _lines.Length)
                {
                    _lines[(_start + _count) % _lines.Length] = new Line(Columns);
                    _count++;
                }
                else
                {
                    // The ring is full: the oldest line becomes the new bottom one.
                    Line reused = _lines[_start];
                    reused.Clear();
                    reused.Fit(Columns);
                    _start = (_start + 1) % _lines.Length;
                    Dropped++;
                }

                continue;
            }

            Line top = Screen(_top);
            for (int row = _top; row < _bottom; row++)
            {
                SetScreen(row, Screen(row + 1));
            }

            top.Clear();
            SetScreen(_bottom, top);
        }
    }

    private void ScrollDown(int lines)
    {
        for (int step = 0; step < lines; step++)
        {
            Line bottom = Screen(_bottom);
            for (int row = _bottom; row > _top; row--)
            {
                SetScreen(row, Screen(row - 1));
            }

            bottom.Clear();
            SetScreen(_top, bottom);
        }
    }

    private void SetScreen(int row, Line line)
    {
        if (_alternate != null)
        {
            _alternate[row] = line;
        }
        else
        {
            _lines[(_start + ScreenStart + row) % _lines.Length] = line;
        }
    }

    private void Escape(char character)
    {
        _state = State.Text;
        switch (character)
        {
            case '[':
                _state = State.Csi;
                _paramCount = 0;
                _params[0] = 0;
                _private = false;
                _hasParam = false;
                break;
            case ']':
                _state = State.Osc;
                break;
            case '(':
            case ')':
            case '*':
            case '+':
                _state = State.Charset;
                break;
            case '7':
                SaveCursor();
                break;
            case '8':
                RestoreCursor();
                break;
            case 'D':
                LineFeed();
                break;
            case 'E':
                CursorColumn = 0;
                LineFeed();
                break;
            case 'M':
                if (CursorRow == _top)
                {
                    ScrollDown(1);
                }
                else if (CursorRow > 0)
                {
                    CursorRow--;
                }

                break;
            case 'c':
                _style = default;
                _top = 0;
                _bottom = Rows - 1;
                Clear();
                break;
        }
    }

    private void Csi(char character)
    {
        if (character >= '0' && character <= '9')
        {
            if (_paramCount == 0)
            {
                _paramCount = 1;
            }

            int at = _paramCount - 1;
            _params[at] = Math.Min(_params[at] * 10 + (character - '0'), 65535);
            _hasParam = true;
            return;
        }

        if (character == ';' || character == ':')
        {
            if (_paramCount == 0)
            {
                _paramCount = 1;
            }

            if (_paramCount < _params.Length)
            {
                _params[_paramCount++] = 0;
            }

            return;
        }

        if (character == '?' || character == '>' || character == '=' || character == '<')
        {
            _private = true;
            return;
        }
        // An intermediate byte (a space, a quote): the final byte follows.
        if (character >= ' ' && character <= '/')
        {
            return;
        }

        _state = State.Text;
        if (_private)
        {
            if (character == 'h' || character == 'l')
            {
                Modes(character == 'h');
            }

            return;
        }

        Command(character);
    }

    private int Param(int index, int fallback = 1)
    {
        int value = index < _paramCount ? _params[index] : 0;
        return value == 0 ? fallback : value;
    }

    private void Command(char final)
    {
        switch (final)
        {
            case 'm':
                Sgr();
                break;
            case 'A':
                CursorRow = Math.Max(CursorRow < _top ? 0 : _top, CursorRow - Param(0));
                break;
            case 'B':
            case 'e':
                CursorRow = Math.Min(CursorRow > _bottom ? Rows - 1 : _bottom, CursorRow + Param(0));
                break;
            case 'C':
            case 'a':
                CursorColumn = Math.Min(Columns - 1, CursorColumn + Param(0));
                break;
            case 'D':
                CursorColumn = Math.Max(0, CursorColumn - Param(0));
                break;
            case 'E':
                CursorColumn = 0;
                CursorRow = Math.Min(Rows - 1, CursorRow + Param(0));
                break;
            case 'F':
                CursorColumn = 0;
                CursorRow = Math.Max(0, CursorRow - Param(0));
                break;
            case 'G':
            case '`':
                CursorColumn = Math.Clamp(Param(0) - 1, 0, Columns - 1);
                break;
            case 'd':
                CursorRow = Math.Clamp(Param(0) - 1, 0, Rows - 1);
                break;
            case 'H':
            case 'f':
                CursorRow = Math.Clamp(Param(0) - 1, 0, Rows - 1);
                CursorColumn = Math.Clamp(Param(1) - 1, 0, Columns - 1);
                break;
            case 'J':
                EraseScreen(_hasParam ? _params[0] : 0);
                break;
            case 'K':
                EraseLine(Screen(CursorRow), _hasParam ? _params[0] : 0);
                break;
            case 'X':
                Blank(Screen(CursorRow), CursorColumn, Math.Min(Columns, CursorColumn + Param(0)));
                break;
            case 'P':
                DeleteChars(Param(0));
                break;
            case '@':
                InsertChars(Param(0));
                break;
            case 'L':
                if (CursorRow >= _top && CursorRow <= _bottom)
                {
                    ShiftLines(Param(0), down: true);
                }

                break;
            case 'M':
                if (CursorRow >= _top && CursorRow <= _bottom)
                {
                    ShiftLines(Param(0), down: false);
                }

                break;
            case 'S':
                ScrollUp(Param(0), scrollback: false);
                break;
            case 'T':
                ScrollDown(Param(0));
                break;
            case 'r':
                _top = Math.Clamp(Param(0) - 1, 0, Rows - 1);
                _bottom = Math.Clamp(Param(1, Rows) - 1, _top, Rows - 1);
                CursorRow = 0;
                CursorColumn = 0;
                break;
            case 's':
                SaveCursor();
                break;
            case 'u':
                RestoreCursor();
                break;
        }

        if (final != 'm')
        {
            _wrapPending = false;
        }
    }

    // Inserting or deleting lines at the cursor: the lines from it to the region's bottom move, and none go into the
    // scrollback.
    private void ShiftLines(int count, bool down)
    {
        int oldTop = _top;
        _top = CursorRow;
        if (down)
        {
            ScrollDown(count);
        }
        else
        {
            ScrollUp(count, scrollback: false);
        }

        _top = oldTop;
        CursorColumn = 0;
    }

    private void SaveCursor()
    {
        _savedColumn = CursorColumn;
        _savedRow = CursorRow;
        _savedStyle = _style;
    }

    private void RestoreCursor()
    {
        CursorColumn = Math.Min(_savedColumn, Columns - 1);
        CursorRow = Math.Min(_savedRow, Rows - 1);
        _style = _savedStyle;
    }

    private void Modes(bool on)
    {
        for (int i = 0; i < Math.Max(1, _paramCount); i++)
        {
            switch (_params[i])
            {
                case 1:
                    ApplicationCursorKeys = on;
                    break;
                case 25:
                    CursorVisible = on;
                    break;
                case 2004:
                    BracketedPaste = on;
                    break;
                case 47:
                case 1047:
                case 1049:
                    SwitchScreen(on);
                    break;
            }
        }
    }

    private void SwitchScreen(bool alternate)
    {
        if (alternate == (_alternate != null))
        {
            return;
        }

        if (alternate)
        {
            _mainSavedColumn = CursorColumn;
            _mainSavedRow = CursorRow;
            _alternate = new Line[Rows];
            for (int i = 0; i < Rows; i++)
            {
                _alternate[i] = new Line(Columns);
            }
        }
        else
        {
            _alternate = null;
            CursorColumn = Math.Min(_mainSavedColumn, Columns - 1);
            CursorRow = Math.Min(_mainSavedRow, Rows - 1);
        }

        _top = 0;
        _bottom = Rows - 1;
        _wrapPending = false;
    }

    private void EraseScreen(int mode)
    {
        switch (mode)
        {
            case 0:
                EraseLine(Screen(CursorRow), 0);
                for (int row = CursorRow + 1; row < Rows; row++)
                {
                    Screen(row).Clear();
                }

                break;
            case 1:
                for (int row = 0; row < CursorRow; row++)
                {
                    Screen(row).Clear();
                }

                EraseLine(Screen(CursorRow), 1);
                break;
            case 2:
                for (int row = 0; row < Rows; row++)
                {
                    Screen(row).Clear();
                }

                break;
            case 3:
                Clear();
                break;
        }
    }

    private void EraseLine(Line line, int mode)
    {
        switch (mode)
        {
            case 0:
                // To the end: cut the line there, or blank it with a background colour.
                if (_style.Background.IsDefault)
                {
                    line.Length = Math.Min(line.Length, CursorColumn);
                    Mend(line, line.Length);
                }
                else
                {
                    Blank(line, CursorColumn, Columns);
                }

                break;
            case 1:
                Blank(line, 0, Math.Min(Columns, CursorColumn + 1));
                break;
            case 2:
                if (_style.Background.IsDefault)
                {
                    line.Clear();
                }
                else
                {
                    Blank(line, 0, Columns);
                }

                break;
        }
    }

    // Spaces in the current background from one column up to another.
    private void Blank(Line line, int from, int to)
    {
        Pad(line, from);
        var blank = new TerminalStyle(default, _style.Background, TerminalAttributes.None);
        for (int i = from; i < to; i++)
        {
            line.Chars[i] = ' ';
            line.Styles[i] = blank;
        }

        Mend(line, from);
        Mend(line, to);

        if (to > line.Length && !blank.IsPlain)
        {
            line.Length = to;
        }
        else if (to > line.Length)
        {
            line.Length = Math.Max(line.Length, from);
        }
    }

    private void DeleteChars(int count)
    {
        Line line = Screen(CursorRow);
        if (CursorColumn >= line.Length)
        {
            return;
        }

        count = Math.Min(count, line.Length - CursorColumn);
        Array.Copy(line.Chars, CursorColumn + count, line.Chars, CursorColumn, line.Length - CursorColumn - count);
        Array.Copy(line.Styles, CursorColumn + count, line.Styles, CursorColumn, line.Length - CursorColumn - count);
        line.Length -= count;
        Mend(line, CursorColumn);
    }

    private void InsertChars(int count)
    {
        Line line = Screen(CursorRow);
        if (CursorColumn >= line.Length)
        {
            return;
        }

        int keep = Math.Min(line.Length, Columns - count) - CursorColumn;
        if (keep > 0)
        {
            Array.Copy(line.Chars, CursorColumn, line.Chars, CursorColumn + count, keep);
            Array.Copy(line.Styles, CursorColumn, line.Styles, CursorColumn + count, keep);
        }

        int end = Math.Min(Columns, CursorColumn + count);
        for (int i = CursorColumn; i < end; i++)
        {
            line.Chars[i] = ' ';
            line.Styles[i] = default;
        }

        line.Length = Math.Min(Columns, line.Length + count);
        Mend(line, CursorColumn);
        Mend(line, end);
        Mend(line, line.Length);
    }

    private void Sgr()
    {
        if (_paramCount == 0)
        {
            _style = default;
            return;
        }

        TerminalColor foreground = _style.Foreground;
        TerminalColor background = _style.Background;
        TerminalAttributes attributes = _style.Attributes;
        for (int i = 0; i < _paramCount; i++)
        {
            int code = _params[i];
            switch (code)
            {
                case 0:
                    foreground = default;
                    background = default;
                    attributes = TerminalAttributes.None;
                    break;
                case 1:
                    attributes |= TerminalAttributes.Bold;
                    break;
                case 2:
                    attributes |= TerminalAttributes.Faint;
                    break;
                case 3:
                    attributes |= TerminalAttributes.Italic;
                    break;
                case 4:
                    attributes |= TerminalAttributes.Underline;
                    break;
                case 7:
                    attributes |= TerminalAttributes.Inverse;
                    break;
                case 8:
                    attributes |= TerminalAttributes.Hidden;
                    break;
                case 9:
                    attributes |= TerminalAttributes.Strikethrough;
                    break;
                case 21:
                case 22:
                    attributes &= ~(TerminalAttributes.Bold | TerminalAttributes.Faint);
                    break;
                case 23:
                    attributes &= ~TerminalAttributes.Italic;
                    break;
                case 24:
                    attributes &= ~TerminalAttributes.Underline;
                    break;
                case 27:
                    attributes &= ~TerminalAttributes.Inverse;
                    break;
                case 28:
                    attributes &= ~TerminalAttributes.Hidden;
                    break;
                case 29:
                    attributes &= ~TerminalAttributes.Strikethrough;
                    break;
                case >= 30 and <= 37:
                    foreground = TerminalColor.Palette(code - 30);
                    break;
                case 38:
                    foreground = Extended(ref i, foreground);
                    break;
                case 39:
                    foreground = default;
                    break;
                case >= 40 and <= 47:
                    background = TerminalColor.Palette(code - 40);
                    break;
                case 48:
                    background = Extended(ref i, background);
                    break;
                case 49:
                    background = default;
                    break;
                case >= 90 and <= 97:
                    foreground = TerminalColor.Palette(code - 90 + 8);
                    break;
                case >= 100 and <= 107:
                    background = TerminalColor.Palette(code - 100 + 8);
                    break;
            }
        }

        _style = new TerminalStyle(foreground, background, attributes);
    }

    // 38;5;n or 38;2;r;g;b (and 48's): the parameters after the code, which it consumes.
    private TerminalColor Extended(ref int parameter, TerminalColor current)
    {
        if (parameter + 1 >= _paramCount)
        {
            return current;
        }

        int kind = _params[parameter + 1];
        if (kind == 5 && parameter + 2 < _paramCount)
        {
            parameter += 2;
            return TerminalColor.Palette(_params[parameter]);
        }

        if (kind == 2 && parameter + 4 < _paramCount)
        {
            parameter += 4;
            return TerminalColor.Rgb(_params[parameter - 2], _params[parameter - 1], _params[parameter]);
        }

        parameter++;
        return current;
    }
}
