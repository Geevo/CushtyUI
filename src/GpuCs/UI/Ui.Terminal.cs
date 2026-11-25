using System.Runtime.CompilerServices;
using GpuCs.Text;

namespace GpuCs.UI;

/// <summary>
/// A terminal's colours: its background and text, the cursor, and the 16 colours programs name (black, red, green,
/// yellow, blue, magenta, cyan and white, then their bright forms). The other 240 of the 256 are xterm's.
/// </summary>
public sealed record TerminalColors(ColorF Background, ColorF Foreground, ColorF Cursor, ColorF[] Palette)
{
    /// <summary>
    /// VS Code's terminal colours, on the theme's background in its text colour. The same theme gives back the same
    /// colours, so asking each render allocates nothing.
    /// </summary>
    public static TerminalColors For(Theme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        TerminalColors? last = theme.IsDark ? s_lastDark : s_lastLight;
        if (last != null && last.Background == theme.Background && last.Foreground == theme.Text)
        {
            return last;
        }

        TerminalColors made = theme.IsDark
            ? new(theme.Background, theme.Text, ColorF.FromRgb(0xb4cbff), DarkPalette)
            : new(theme.Background, theme.Text, ColorF.FromRgb(0x26384e), LightPalette);
        if (theme.IsDark)
        {
            s_lastDark = made;
        }
        else
        {
            s_lastLight = made;
        }

        return made;
    }

    private static TerminalColors? s_lastDark;
    private static TerminalColors? s_lastLight;

    private static readonly ColorF[] DarkPalette = Colors(
        0x000000, 0xcd3131, 0x0dbc79, 0xe5e510, 0x2472c8, 0xbc3fbc, 0x11a8cd, 0xe5e5e5,
        0x666666, 0xf14c4c, 0x23d18b, 0xf5f543, 0x3b8eea, 0xd670d6, 0x29b8db, 0xe5e5e5);

    private static readonly ColorF[] LightPalette = Colors(
        0x000000, 0xcd3131, 0x107c10, 0x949800, 0x0451a5, 0xbc05bc, 0x0598bc, 0x555555,
        0x666666, 0xcd3131, 0x14ce14, 0xb5ba00, 0x0451a5, 0xbc05bc, 0x0598bc, 0xa5a5a5);

    private static ColorF[] Colors(params uint[] rgb)
    {
        var colors = new ColorF[rgb.Length];
        for (int i = 0; i < rgb.Length; i++)
        {
            colors[i] = ColorF.FromRgb(rgb[i]);
        }

        return colors;
    }

    /// <summary>
    /// A program's colour: the 16 of <see cref="Palette"/>, xterm's 6×6×6 cube and grey ramp, or RGB.
    /// </summary>
    public ColorF Of(TerminalColor color, ColorF fallback)
    {
        if (color.IsRgb)
        {
            return ColorF.FromRgb((uint)color.Index);
        }

        if (!color.IsPalette)
        {
            return fallback;
        }

        int index = color.Index;
        if (index < 16)
        {
            return index < Palette.Length ? Palette[index] : fallback;
        }

        if (index < 232)
        {
            int cube = index - 16;
            return new ColorF(Level(cube / 36), Level(cube / 6 % 6), Level(cube % 6));
        }

        float grey = (8 + ((index - 232) * 10)) / 255f;
        return new ColorF(grey, grey, grey);
    }

    private static float Level(int step) => step == 0 ? 0 : (55 + (step * 40)) / 255f;
}

// A terminal's lines drawn from a TerminalBuffer: a row a line, only those on screen, each a paragraph of the
// buffer's characters with a span for each run of cells drawn alike.
public sealed partial class Ui<TMsg>
{
    /// <summary>A terminal row's height against its text size, as Ghostty's renderer rounds it.</summary>
    public const float TerminalLineHeight = 1.35f;

    /// <summary>The space round a terminal's cells.</summary>
    public const float TerminalPadding = 4;

    /// <summary>The height of a terminal's row at <paramref name="fontSize"/>.</summary>
    public static float TerminalRowHeight(float fontSize) => MathF.Max(1, MathF.Round(fontSize * TerminalLineHeight));

    /// <summary>
    /// <paramref name="buffer"/>'s scrollback and screen in a monospace <paramref name="font"/> (bold cells in
    /// <paramref name="bold"/>), scrolling, its end in view as output comes, only the rows on screen described. Its
    /// cursor is a block in <see cref="TerminalColors.Cursor"/> while <paramref name="cursor"/> is true. Make the
    /// buffer the size this element is laid out at: <c>OnResize</c>, then <c>Tree.TryGetLaidOutBounds</c> and
    /// <see cref="TerminalBuffer.Resize"/> with the cells that fit (<see cref="TerminalRowHeight"/> high, the font's
    /// advance wide). Keys go to it with <c>OnKey</c> and <c>OnText</c>, and <c>Focusable</c>.
    /// </summary>
    private Element<TMsg> TerminalCore(
        TerminalBuffer buffer, TerminalColors colors, FontId font, FontId bold, float fontSize = 13, bool cursor = true,
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentNullException.ThrowIfNull(colors);
        Source(callerFile, callerLine, callerMember);
        float rowHeight = TerminalRowHeight(fontSize);
        Element<TMsg> root = ColumnCore()
            .Fill(colors.Background)
            .Padding(TerminalPadding)
            .Scroll(ScrollMode.Vertical)
            .Virtualize(buffer.LineCount, rowHeight)
            .StickToEnd()
            .Selectable();
        using (ChildScope<TMsg> rows = root.Begin())
        {
            for (int line = rows.First; line < rows.End; line++)
            {
                TerminalRow(buffer, colors, font, bold, fontSize, rowHeight, line, cursor);
            }
        }

        return root;
    }

    private void TerminalRow(
        TerminalBuffer buffer,
        TerminalColors colors,
        FontId font,
        FontId bold,
        float fontSize,
        float rowHeight,
        int line,
        bool showCursor)
    {
        ReadOnlySpan<char> text = buffer.LineText(line);
        ReadOnlySpan<TerminalStyle> styles = buffer.LineStyles(line);
        int cursorAt = showCursor && buffer.CursorVisible && line == buffer.ScreenStart + buffer.CursorRow
            ? buffer.CursorColumn
            : -1;
        // A line's key is its number since the terminal started, so rows keep theirs as lines scroll away.
        long number = buffer.Dropped + line;
        Element<TMsg> row = ParagraphCore()
            .Key(number)
            .FillWidth()
            .Height(rowHeight)
            .Wrap(false)
            .Font(font)
            .FontSize(fontSize)
            .LineHeight(rowHeight / fontSize)
            .TextColor(colors.Foreground);
        using (row.Begin())
        {
            int width = Math.Min(text.Length, buffer.Columns);
            int at = 0;
            while (at < width)
            {
                TerminalStyle style = styles[at];
                int end = at + 1;
                while (end < width && styles[end] == style && end != cursorAt)
                {
                    end++;
                }

                if (at == cursorAt)
                {
                    end = at + 1;
                }

                int start = CharCount;
                AppendChars(text[at..end]);
                Element<TMsg> span = NewSpan(start);
                TerminalSpan(span, style, colors, bold, at == cursorAt);
                at = end;
            }

            // The cursor past the line's end: blanks up to it, and a block.
            if (cursorAt >= width)
            {
                int start = CharCount;
                for (int i = width; i < cursorAt; i++)
                {
                    AppendChars(" ");
                }

                if (cursorAt > width)
                {
                    NewSpan(start);
                }

                start = CharCount;
                AppendChars(" ");
                TerminalSpan(NewSpan(start), default, colors, bold, cursor: true);
            }
        }
    }

    private static void TerminalSpan(
        Element<TMsg> span,
        TerminalStyle style,
        TerminalColors colors,
        FontId bold,
        bool cursor)
    {
        TerminalAttributes attributes = style.Attributes;
        ColorF foreground = colors.Of(style.Foreground, colors.Foreground);
        ColorF background = colors.Of(style.Background, colors.Background);
        bool filled = !style.Background.IsDefault;
        if ((attributes & TerminalAttributes.Inverse) != 0 ^ cursor)
        {
            (foreground, background) = (background, foreground);
            filled = true;
        }

        if (cursor)
        {
            background = colors.Cursor;
        }

        if ((attributes & TerminalAttributes.Faint) != 0)
        {
            foreground = foreground.WithAlpha(foreground.A * 0.5f);
        }

        if ((attributes & TerminalAttributes.Hidden) != 0)
        {
            foreground = background;
        }

        span.TextColor(foreground);
        if (filled)
        {
            span.Fill(background);
        }

        if ((attributes & TerminalAttributes.Bold) != 0)
        {
            span.Font(bold);
        }

        if ((attributes & TerminalAttributes.Underline) != 0)
        {
            span.Underline();
        }

        if ((attributes & TerminalAttributes.Strikethrough) != 0)
        {
            span.Strikethrough();
        }
    }
}
