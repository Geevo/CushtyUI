# TerminalBuffer

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Sealed class: What a terminal shows: the output of a program read as VT100 and xterm escape sequences into a grid of cells, with the lines that scrolled off its top kept for scrolling back. It reads text, carriage returns, line feeds, backspaces and tabs; SGR (bold, faint, italic, underline, inverse, strikethrough, the 16 colours, the 256 and RGB); cursor moves, erasing in the line and the screen, inserting and deleting characters and lines, a scroll region, saving the cursor, the alternate screen and showing or hiding the cursor. Window titles and other OSC strings are read and left out. A character is one cell: wide characters take one, and one past U+FFFF two, its UTF-16 halves, which wrap together.

- `TerminalBuffer(int columns = 80, int rows = 24, int scrollback = 5000)`
- `bool AlternateScreen { get; }`: A full-screen program has the alternate screen: there's no scrollback while it does.
- `bool ApplicationCursorKeys { get; private set; }`: The program asked for the arrow keys as ESC O A rather than ESC [ A (DECCKM).
- `bool BracketedPaste { get; private set; }`: The program wants pasted text between ESC [ 200 ~ and ESC [ 201 ~.
- `int Columns { get; private set; }`
- `int CursorColumn { get; private set; }`: The cursor's column, from 0.
- `int CursorRow { get; private set; }`: The cursor's row on the screen, from 0.
- `bool CursorVisible { get; private set; }`
- `long Dropped { get; private set; }`: Lines dropped from the top of the scrollback so far: a line's number less this is its index.
- `int LineCount { get; }`: The lines there are to show: the scrollback and the screen, or the alternate screen alone.
- `int Rows { get; private set; }`
- `int ScreenStart { get; }`: The index of the screen's first line among `TerminalBuffer.LineCount`.
- `int Version { get; private set; }`: Changes each time something written changes what's shown.
- `void Clear()`: Forgets the scrollback and blanks the screen, the cursor going to its top left.
- `string LineString(int line)`: The whole of a line as text, for tests and copying.
- `ReadOnlySpan<TerminalStyle> LineStyles(int line)`: A line's cells' styles, as many as `LineText` has characters.
- `ReadOnlySpan<char> LineText(int line)`: A line's characters, up to its last written cell.
- `void Resize(int columns, int rows)`: Makes the screen `columns` by `rows`: lines keep their text (a line longer than the width is cut where it's drawn, not wrapped again), and a shorter screen keeps its bottom lines, the ones above going into the scrollback.
- `void Write(ReadOnlySpan<char> data)`: Reads a program's output.
