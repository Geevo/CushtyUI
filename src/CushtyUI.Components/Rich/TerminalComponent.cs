using System.Runtime.CompilerServices;
using CushtyUI.Text;

namespace CushtyUI;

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
        if (Made.TryGetValue(theme, out TerminalColors? last) && Fits(last, theme))
        {
            return last;
        }

        TerminalColors made = theme.IsDark
            ? new(theme.Background, theme.Text, ColorF.FromRgb(0xb4cbff), DarkPalette)
            : new(theme.Background, theme.Text, ColorF.FromRgb(0x26384e), LightPalette);
        // Two windows' threads asking at once for a theme not asked for before keep the first's, so each is given the
        // same colours after (the second's replaced the first's, which its thread had already been given).
        if (last == null)
        {
            if (Made.TryAdd(theme, made))
            {
                return made;
            }

            if (Made.TryGetValue(theme, out TerminalColors? first) && Fits(first, theme))
            {
                return first;
            }
        }

        Made.AddOrUpdate(theme, made);
        return made;
    }

    private static bool Fits(TerminalColors colors, Theme theme) =>
        colors.Background == theme.Background && colors.Foreground == theme.Text;

    // Each theme's colours, kept while the theme is: two windows on different themes, or tests on many at once, each
    // find their own (one kept for dark and one for light made them again each time the two took turns).
    private static readonly ConditionalWeakTable<Theme, TerminalColors> Made = [];

    private static readonly ColorF[] DarkPalette = Colors(
        0x000000, 0xcd3131, 0x0dbc79, 0xe5e510, 0x2472c8, 0xbc3fbc, 0x11a8cd, 0xe5e5e5,
        0x666666, 0xf14c4c, 0x23d18b, 0xf5f543, 0x3b8eea, 0xd670d6, 0x29b8db, 0xe5e5e5);

    private static readonly ColorF[] LightPalette = Colors(
        0x000000, 0xcd3131, 0x00bc00, 0x949800, 0x0451a5, 0xbc05bc, 0x0598bc, 0x555555,
        0x666666, 0xcd3131, 0x14ce14, 0xb5ba00, 0x0451a5, 0xbc05bc, 0x0598bc, 0xa5a5a5);

    private static ColorF[] Colors(params uint[] rgb)
    {
        var result = new ColorF[rgb.Length];
        for (int i = 0; i < rgb.Length; i++)
        {
            result[i] = ColorF.FromRgb(rgb[i]);
        }

        return result;
    }

    // Cube levels (0..5) and greyscale ramp (232..255) of the xterm 256-colour table.
    private static readonly byte[] Cube = [0, 95, 135, 175, 215, 255];

    /// <summary>The colour a cell carries, or <paramref name="fallback"/> when it has none.</summary>
    public ColorF Of(TerminalColor color, ColorF fallback)
    {
        if (color.IsPalette)
        {
            int index = color.Index;
            if (index < 16)
            {
                return index < Palette.Length ? Palette[index] : fallback;
            }

            if (index < 232)
            {
                int entry = index - 16;
                return new ColorF(
                    Cube[entry / 36] / 255f,
                    Cube[entry / 6 % 6] / 255f,
                    Cube[entry % 6] / 255f);
            }

            float grey = (8 + ((index - 232) * 10)) / 255f;
            return new ColorF(grey, grey, grey);
        }

        if (color.IsRgb)
        {
            return ColorF.FromRgb((uint)color.Index);
        }

        return fallback;
    }
}

public static partial class UiComponents
{
    /// <summary>A terminal row's height against its text size, as Ghostty's renderer rounds it.</summary>
    public const float TerminalLineHeight = 1.35f;

    /// <summary>The space round a terminal's cells.</summary>
    public const float TerminalPadding = 4;

    /// <summary>The height of a terminal's row at <paramref name="fontSize"/>.</summary>
    public static float TerminalRowHeight(float fontSize) => MathF.Max(1, MathF.Round(fontSize * TerminalLineHeight));

    /// <summary>
    /// <paramref name="buffer"/>'s scrollback and screen in a monospace <paramref name="font"/> (bold cells in
    /// <paramref name="bold"/>), scrolling, its end in view as output comes, only the rows on screen described.
    /// </summary>
    private static Element<TMsg> TerminalCore<TMsg>(
        Ui<TMsg> ui,
        TerminalBuffer buffer,
        TerminalColors colors,
        FontId font,
        FontId bold,
        float fontSize = 13,
        bool cursor = true,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentNullException.ThrowIfNull(colors);
        float rowHeight = TerminalRowHeight(fontSize);
        Element<TMsg> root = ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Column)
            .Fill(colors.Background)
            .Pad(TerminalPadding)
            .Scroll(ScrollMode.Vertical)
            .Virtualize(buffer.LineCount, rowHeight)
            .StickToEnd()
            .Selectable();
        using (Container<TMsg> open = ui.Open(root))
        {
            foreach (int line in open.RowsOnScreen)
            {
                TerminalRow(ui, buffer, colors, font, bold, fontSize, rowHeight, line, cursor);
            }
        }

        return root;
    }

    private static void TerminalRow<TMsg>(
        Ui<TMsg> ui,
        TerminalBuffer buffer,
        TerminalColors colors,
        FontId font,
        FontId bold,
        float fontSize,
        float rowHeight,
        int line,
        bool showCursor) where TMsg : struct
    {
        ReadOnlySpan<char> text = buffer.LineText(line);
        ReadOnlySpan<TerminalStyle> styles = buffer.LineStyles(line);
        int cursorAt = showCursor && buffer.CursorVisible && line == buffer.ScreenStart + buffer.CursorRow
            ? buffer.CursorColumn
            : -1;
        long number = buffer.Dropped + line;
        using (ui.Paragraph(id: number)
            .FillWidth()
            .Height(rowHeight)
            .Wrap(false)
            .Font(font)
            .FontSize(fontSize)
            .LineHeight(rowHeight / fontSize)
            .TextColor(colors.Foreground))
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

                Element<TMsg> span = ui.Span(text[at..end]);
                TerminalSpan(span, style, colors, bold, at == cursorAt);
                at = end;
            }

            if (cursorAt >= width)
            {
                int remaining = cursorAt - width;
                if (remaining > 0)
                {
                    Span<char> blanks = stackalloc char[Math.Min(remaining, 256)];
                    blanks.Fill(' ');
                    while (remaining > 0)
                    {
                        int chunk = Math.Min(remaining, blanks.Length);
                        ui.Span(blanks[..chunk]);
                        remaining -= chunk;
                    }
                }

                TerminalSpan(ui.Span(" "), default, colors, bold, cursor: true);
            }
        }
    }

    private static void TerminalSpan<TMsg>(
        Element<TMsg> span,
        TerminalStyle style,
        TerminalColors colors,
        FontId bold,
        bool cursor) where TMsg : struct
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
