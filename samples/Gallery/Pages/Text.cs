// Text: the type scale, styles, rich paragraphs with links, selection, wrapping that follows a width you drag,
// alignment, truncation, and the world's scripts and emoji from the system's fonts.

using GpuCs;
using GpuCs.Text;
using GpuCs.UI;
using static Parts;

public sealed partial class TextPage
{
    private readonly record struct TypeStep(string Name, float Size, bool Bold);

    private static readonly TypeStep[] TypeScale =
    [
        new("Display", Look.Display, true),
        new("Title", Look.Title, true),
        new("Heading", Look.Heading, true),
        new("Lead", Look.Lead, false),
        new("Body", Look.Body, false),
        new("Small", Look.Small, false),
        new("Caption", Look.Caption, false),
    ];

    private static readonly string[] Scripts =
    [
        "Ελληνικά: Καλημέρα κόσμε",
        "Русский: Привет, мир",
        "العربية: مرحبا بالعالم",
        "עברית: שלום עולם",
        "हिन्दी: नमस्ते दुनिया",
        "日本語: こんにちは世界",
        "한국어: 안녕하세요 세계",
        "Emoji: 🎉 🚀 ✨ 🦊 🍕 🌈",
    ];

    private const string Flowing =
        "Text wraps at spaces to the width it is given, and moves to its new lines on a spring as the width changes. " +
        "Drag the slider and watch the lines reflow, each frame laid out again without allocating.";

    private readonly SliderState _textWidth = new(200, 620, 420, step: 1);
    private int _linkClicks;

    public void Render(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        Header(
            ui,
            "COMPONENTS",
            "Text",
            "Labels and paragraphs, shaped with HarfBuzz and drawn from a glyph atlas on the GPU. " +
            "Select any of it, follow its links, and drag to see it reflow.");

        using (Card(ui, 2, "Type scale", "The gallery's seven sizes, from the hero's display type down to captions."))
        using (ui.Column(key: 1, gap: 14))
        {
            for (int i = 0; i < TypeScale.Length; i++)
            {
                TypeStep step = TypeScale[i];
                using (ui.Row(key: i + 1, gap: 16, alignItems: Align.Center))
                {
                    ui.Text(
                        step.Name,
                        key: 1,
                        grow: true,
                        ellipsis: true,
                        fontSize: step.Size,
                        lineHeight: 1.15f).Bold(step.Bold);
                    ui.Text($"{step.Size:0} px", key: 2, fontSize: Look.Caption, textColor: theme.MutedText);
                }
            }
        }

        using (ui.Grid(key: 3, gap: 16, columns: 2))
        {
            using (Card(ui, 1, "Styles", "Weights, decorations and colours, alone or together."))
            using (ui.Column(key: 1, gap: 10))
            {
                ui.Text("Regular, the body of the page", key: 1);
                ui.Text("Semibold, for what matters", key: 2, bold: true);
                ui.Text("Italic, for a word of emphasis", key: 3).Italic();
                ui.Text("Underlined, at the font's own line", key: 4).Underline();
                ui.Text("Struck out, but still there", key: 5, textColor: theme.MutedText).Strikethrough();
                using (ui.Row(key: 6, gap: 14, wrapItems: true))
                {
                    ui.Text("Accent", key: 1, bold: true, textColor: theme.AccentText);
                    ui.Text("Success", key: 2, bold: true, textColor: theme.Success);
                    ui.Text("Warning", key: 3, bold: true, textColor: theme.Warning);
                    ui.Text("Error", key: 4, bold: true, textColor: theme.Error);
                    ui.Text("Muted", key: 5, bold: true, textColor: theme.MutedText);
                }
            }

            using (Card(
                ui,
                2,
                "Rich paragraphs",
                "Runs of different styles in one paragraph, wrapped as one. Links are spans that click."))
            {
                using (ui.Paragraph(key: 1, wrap: true, lineHeight: 1.55f))
                {
                    ui.Span("A paragraph can mix ");
                    ui.Span("bold", bold: true);
                    ui.Span(", ");
                    ui.Span("italic").Italic();
                    ui.Span(", ");
                    ui.Span("larger", fontSize: Look.Heading, bold: true);
                    ui.Span(" and ");
                    ui.Span("smaller", fontSize: Look.Caption);
                    ui.Span(" text, ");
                    ui.Span("colour", textColor: theme.AccentText, bold: true);
                    ui.Span(" and ");
                    ui.Span(
                        "a link that you can press",
                        textColor: theme.AccentText,
                        onClick: PressLinkCommand).Underline();
                    ui.Span(", all on shared baselines.");
                }
                Element<Command> clicks;
                if (_linkClicks == 0)
                    clicks = ui.Text("The link hasn't been pressed.");
                else if (_linkClicks == 1)
                    clicks = ui.Text("The link was pressed once.");
                else
                    clicks = ui.Text($"The link was pressed {_linkClicks} times.");
                clicks.Key(2).FontSize(Look.Small).TextColor(theme.MutedText);
            }
        }

        using (Card(ui, 4, "Wrapping", "Drag to change the width of the box below."))
        {
            using (ui.Row(key: 1, gap: 16, alignItems: Align.Center))
            {
                ui.Slider(_textWidth, key: 1, width: 320, label: "Width");
                ui.Text($"{_textWidth.Value:0} px wide", key: 2, fontSize: Look.Small, textColor: theme.MutedText);
            }
            ColorF boxFill = theme.Accent.WithAlpha(theme.IsDark ? 0.08f : 0.05f);
            using (ui.Column(
                key: 2,
                width: (float)_textWidth.Value,
                padding: 16,
                radius: Look.ControlRadius,
                fill: boxFill,
                border: (1, theme.Accent.WithAlpha(0.35f))))
                ui.Text(Flowing, key: 1, wrap: true, lineHeight: 1.5f);
        }

        using (ui.Grid(key: 5, gap: 16, columns: 2))
        {
            using (Card(ui, 1, "Alignment and truncation", "Start, centre and end, and a line too long for its box."))
            using (ui.Column(key: 1, gap: 8))
            {
                ui.Text(
                    "Aligned to the start",
                    key: 1,
                    fillWidth: true,
                    padding: (10, 6),
                    textAlign: TextAlign.Start,
                    radius: 8,
                    fill: theme.Hover);
                ui.Text(
                    "Centred",
                    key: 2,
                    fillWidth: true,
                    padding: (10, 6),
                    textAlign: TextAlign.Center,
                    radius: 8,
                    fill: theme.Hover);
                ui.Text(
                    "Aligned to the end",
                    key: 3,
                    fillWidth: true,
                    padding: (10, 6),
                    textAlign: TextAlign.End,
                    radius: 8,
                    fill: theme.Hover);
                ui.Text(
                    "A line far too long for the box it is in ends with an ellipsis, not off the edge",
                    key: 4,
                    fillWidth: true,
                    ellipsis: true,
                    padding: (10, 6),
                    radius: 8,
                    fill: theme.Hover);
            }

            using (Card(ui, 2, "Selection", "Drag across, double-click a word, triple-click a paragraph, then Ctrl+C."))
            using (ui.Column(key: 1, gap: 10).Selectable())
            {
                ui.Text("One selection can run across labels and paragraphs.", key: 1, wrap: true, bold: true);
                ui.Text("Start dragging in this line and carry on into the next one: both are selected, " +
                        "and copying takes the text of each, in order.").Key(2)
                    .Wrap()
                    .LineHeight(1.5f).TextColor(theme.MutedText);
            }
        }

        using (Card(
            ui,
            6,
            "Every script",
            "Fonts the system has fill in what the app's own font lacks: right to left, complex scripts, CJK " +
            "and colour emoji."))
        using (ui.Grid(key: 1, gap: 12, columns: 2))
        {
            for (int i = 0; i < Scripts.Length; i++)
            {
                ui.Text(
                    Scripts[i],
                    key: i + 1,
                    padding: (12, 10),
                    ellipsis: true,
                    fontSize: Look.Lead,
                    radius: Look.ControlRadius,
                    fill: theme.Hover);
            }
        }
    }

    [Command]
    private void PressLink() => _linkClicks++;
}

// Until every page is a class of its own, the shell reaches this one through these.
public sealed partial class GalleryApp
{
    private readonly TextPage _textPage = new();

    private void ShowText(Ui<Command> ui) => _textPage.Render(ui);

    private static void UpdateText(Msg msg)
    {
    }
}
