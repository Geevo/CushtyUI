// What the Gallery's views share: GalleryView (the app's base view with Header, Card, IconButton, SummaryTile and
// StageFill) and reusable Element style extensions.

using System.Runtime.CompilerServices;
using GpuCs;
using GpuCs.Imaging;
using GpuCs.UI;

/// <summary>
/// Base view for Gallery pages: brings shared chrome (<see cref="Header"/>, <see cref="Card"/>,
/// <see cref="IconButton"/>, <see cref="SummaryTile"/>, <see cref="StageFill"/>) directly into scope without
/// <c>this.</c> or passing a builder around.
/// </summary>
public abstract class GalleryView : Page
{
    /// <summary>The top of a page: what kind of page, its name and what it shows, and a button that shows the
    /// page's code.</summary>
    protected void Header(string kind, string title, string text, [CallerFilePath] string file = "")
    {
        int spot = CodeBehind.SpotOf(file, 0, title);
        using (Column().Gap(10))
        {
            using (Row().Gap(12).ItemsCenter())
            {
                Text(kind).Grow().Caption().Bold().TextColor(Colors.AccentText);
                CodeButton(2, spot);
            }

            Text(title).Title().Bold().Wrap().LineHeight(1.1f).HeadingLevel(1);
            Text(text).MaxWidth(680).Lead().Muted().Wrap().LineHeight(1.45f);
        }
    }

    /// <summary>A card on a page: a title, a line on what it is for and a button that shows its code, then its
    /// stage. The code is found by the line that calls this.</summary>
    [Opens]
    protected Container Card(
        int key,
        string title,
        string text,
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0)
    {
        int spot = CodeBehind.SpotOf(file, line, title);
        Container card = Column(id: key).Pad(24).Gap(18).CardSurface(Colors);
        using (Row().Gap(12).ItemsStart())
        {
            using (Column().Grow().Gap(4))
            {
                Text(title).Lead().Bold().Wrap().HeadingLevel(2);
                Text(text).Small().Muted().Wrap().LineHeight(1.4f);
            }

            CodeButton(2, spot);
        }

        return card;
    }

    /// <summary>Cards side by side, or one under another where the system's text is too large for them to share the
    /// width. <paramref name="cardWidth"/> is the least a card wants at the usual size.</summary>
    [Opens]
    protected Container CardGrid(
        int columns = 2,
        float cardWidth = 300,
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0)
    {
        Container grid = Grid(callerFile: file, callerLine: line).Gap(16);
        bool stacked = grid.Below(cardWidth * columns * TextScale);
        return grid.Columns(stacked ? 1 : columns);
    }

    /// <summary>An icon button sized 36x36 with hover/pressed feedback and tooltip.</summary>
    protected Element IconButton(int key, VectorPath icon, string tip, ColorF colour, Command click)
    {
        using (Container button = Column(id: key, role: Role.Button)
            .Size(36).Center()
            .HoverFill(Colors.Hover).PressedFill(Colors.Pressed).Radius(8)
            .Tooltip(tip).OnClick(click))
        {
            Icon(icon).Decorative().Size(18).TextColor(colour);
            return button;
        }
    }

    /// <summary>A grid summary tile with a muted uppercase-style title.</summary>
    [Opens]
    protected Container SummaryTile(int key, string title)
    {
        Container tile = Column(id: key, role: Role.Group, label: title)
            .FillWidth().PadX(20).PadY(18).Gap(6)
            .Fill(Colors.Surface).Radius(Look.CardRadius).Border(1, Colors.Border);
        Text(title).Caption().Bold().Muted();
        return tile;
    }

    /// <summary>A faint wash for a stage, lighter in dark mode and darker in light.</summary>
    protected ColorF StageFill() => Parts.StageFill(Colors);

    private void CodeButton(int key, int spot)
    {
        string label = CodeBehind.LabelOf(spot);
        IconButton(key, Look.CodeMark, label, Colors.MutedText, GalleryApp.ShowCodeCommandFor(spot));
    }
}

/// <summary>Reusable <see cref="Element{TMsg}"/> style presets shared across Gallery views.</summary>
internal static class GalleryStyles
{
    /// <summary>Standard elevated card surface: fill, radius, border and subtle shadow.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Element<TMsg> CardSurface<TMsg>(this Element<TMsg> element, Theme colors) where TMsg : struct
    {
        ColorF shadow = new(0, 0, 0, colors.IsDark ? 0.25f : 0.04f);
        return element
            .Fill(colors.Surface).Radius(Look.CardRadius).Border(1, colors.Border)
            .Shadow(0, 1, 2, shadow);
    }

    /// <inheritdoc cref="CardSurface{TMsg}(Element{TMsg}, Theme)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Container<TMsg> CardSurface<TMsg>(this Container<TMsg> container, Theme colors)
        where TMsg : struct
    {
        ((Element<TMsg>)container).CardSurface(colors);
        return container;
    }
}

internal static class Parts
{
    // A faint wash for a stage, lighter in dark mode and darker in light.
    internal static ColorF StageFill(Theme theme) =>
        theme.IsDark ? new ColorF(1, 1, 1, 0.03f) : new ColorF(0, 0, 0, 0.025f);
}
