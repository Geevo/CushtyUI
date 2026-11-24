// What the Gallery's pages share: a page's header, a card, a stage's fill, a row of icon buttons and a summary
// tile. Each page file reads them with `using static Parts;`.

using System.Runtime.CompilerServices;
using GpuCs;
using GpuCs.Desktop;
using GpuCs.UI;

internal static class Parts
{
    /// <summary>The top of a page: what kind of page, its name and what it shows, and a button that shows the
    /// page's code.</summary>
    internal static void Header(
        Ui<Command> ui, string kind, string title, string text, [CallerFilePath] string file = "")
    {
        Theme theme = ui.Theme;
        int spot = CodeBehind.SpotOf(file, 0, title);
        using (ui.Column(key: 1, gap: 10))
        {
            using (ui.Row(key: 4, gap: 12, alignItems: Align.Center))
            {
                ui.Text(kind, key: 1, grow: true, fontSize: Look.Caption, bold: true, textColor: theme.AccentText);
                CodeButton(ui, 2, spot);
            }

            ui.Text(title, key: 2, fontSize: Look.Title, bold: true, lineHeight: 1.1f);
            ui.Text(
                text,
                key: 3,
                fontSize: Look.Lead,
                textColor: theme.MutedText,
                wrap: true,
                maxWidth: 680,
                lineHeight: 1.45f);
        }
    }

    /// <summary>A card on a page: a title, a line on what it is for and a button that shows its code, then its
    /// stage. The code is found by the line that calls this.</summary>
    internal static Element<Command> Card(
        Ui<Command> ui,
        int key,
        string title,
        string text,
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0)
    {
        Theme theme = ui.Theme;
        int spot = CodeBehind.SpotOf(file, line, title);
        ColorF shadow = new(0, 0, 0, theme.IsDark ? 0.25f : 0.04f);
        Element<Command> card = ui.Column(
            key: key,
            gap: 18,
            padding: 24,
            radius: Look.CardRadius,
            fill: theme.Surface,
            border: (1, theme.Border),
            shadow: new BoxShadow(0, 1, 2, shadow));
        using (ui.Row(key: 100, gap: 12, alignItems: Align.Start))
        {
            using (ui.Column(key: 1, grow: true, gap: 4))
            {
                ui.Text(title, key: 1, fontSize: Look.Lead, bold: true);
                ui.Text(text, key: 2, fontSize: Look.Small, textColor: theme.MutedText, wrap: true, lineHeight: 1.4f);
            }

            CodeButton(ui, 2, spot);
        }

        return card;
    }

    // The button that opens an example's code over the page.
    private static void CodeButton(Ui<Command> ui, int key, int spot)
    {
        Theme theme = ui.Theme;
        string label = CodeBehind.LabelOf(spot);
        IconButton(ui, key, Look.CodeMark, label, theme.MutedText, GalleryApp.ShowCodeCommandFor(spot));
    }

    // A faint wash for a stage, lighter in dark mode and darker in light.
    internal static ColorF StageFill(Theme theme) =>
        theme.IsDark ? new ColorF(1, 1, 1, 0.03f) : new ColorF(0, 0, 0, 0.025f);

    // Formats into a buffer on the caller's stack, so a label that changes as a slider moves allocates nothing.
    // Text that doesn't fit is cut to the buffer.
    internal static ReadOnlySpan<char> Format(
        Span<char> buffer,
        [System.Runtime.CompilerServices.InterpolatedStringHandlerArgument(nameof(buffer))]
        ref MemoryExtensions.TryWriteInterpolatedStringHandler text)
    {
        return MemoryExtensions.TryWrite(buffer, ref text, out int written) ? buffer[..written] : buffer;
    }

    internal static Element<Command> IconButton(
        Ui<Command> ui, int key, GpuCs.Imaging.VectorPath icon, string tip, ColorF colour, Command click)
    {
        Theme theme = ui.Theme;
        using (Element<Command> button = ui.Column(
            key: key,
            role: Role.Button,
            label: tip,
            tooltip: tip,
            size: 36,
            center: true,
            radius: 8,
            hoverFill: theme.Hover,
            pressedFill: theme.Pressed,
            onClick: click))
        {
            ui.Icon(icon, key: 1, role: Role.Decoration, size: 18, textColor: colour);
            return button;
        }
    }

    internal static Element<Command> SummaryTile(Ui<Command> ui, int key, Theme theme, string title)
    {
        // A grid cell each (Stocks three across, RMM four or two): the tile fills it.
        Element<Command> tile = ui.Column(
            key: key,
            role: Role.Group,
            label: title,
            fillWidth: true,
            gap: 6,
            padding: (20, 18),
            radius: Look.CardRadius,
            fill: theme.Surface,
            border: (1, theme.Border));
        ui.Text(title, key: 1, fontSize: Look.Caption, bold: true, textColor: theme.MutedText);
        return tile;
    }
}
