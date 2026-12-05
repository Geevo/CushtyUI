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
        using (ui.Column().Gap(14))
        {
            for (int i = 0; i < TypeScale.Length; i++)
            {
                TypeStep step = TypeScale[i];
                using (ui.Row(id: i + 1).Gap(16).AlignItems(Align.Center))
                {
                    ui.Text(step.Name).Grow().FontSize(step.Size).Ellipsis().LineHeight(1.15f).Bold(step.Bold);
                    ui.Text($"{step.Size:0} px").FontSize(Look.Caption).TextColor(theme.MutedText);
                }
            }
        }

        using (ui.Grid().Gap(16).Columns(2))
        {
            using (Card(ui, 1, "Styles", "Weights, decorations and colours, alone or together."))
            using (ui.Column().Gap(10))
            {
                ui.Text("Regular, the body of the page");
                ui.Text("Semibold, for what matters").Bold();
                ui.Text("Italic, for a word of emphasis").Italic();
                ui.Text("Underlined, at the font's own line").Underline();
                ui.Text("Struck out, but still there").TextColor(theme.MutedText).Strikethrough();
                using (ui.Row().Gap(14).WrapItems())
                {
                    ui.Text("Accent").Bold().TextColor(theme.AccentText);
                    ui.Text("Success").Bold().TextColor(theme.Success);
                    ui.Text("Warning").Bold().TextColor(theme.Warning);
                    ui.Text("Error").Bold().TextColor(theme.Error);
                    ui.Text("Muted").Bold().TextColor(theme.MutedText);
                }
            }

            using (Card(
                ui,
                2,
                "Rich paragraphs",
                "Runs of different styles in one paragraph, wrapped as one. Links are spans that click."))
            {
                using (ui.Paragraph().Wrap().LineHeight(1.55f))
                {
                    ui.Span("A paragraph can mix ");
                    ui.Span("bold").Bold();
                    ui.Span(", ");
                    ui.Span("italic").Italic();
                    ui.Span(", ");
                    ui.Span("larger").FontSize(Look.Heading).Bold();
                    ui.Span(" and ");
                    ui.Span("smaller").FontSize(Look.Caption);
                    ui.Span(" text, ");
                    ui.Span("colour").Bold().TextColor(theme.AccentText);
                    ui.Span(" and ");
                    ui.Span("a link that you can press")
                        .TextColor(theme.AccentText)
                        .OnClick(PressLinkCommand).Underline();
                    ui.Span(", all on shared baselines.");
                }

                Element<Command> clicks;
                if (_linkClicks == 0)
                {
                    clicks = ui.Text("The link hasn't been pressed.");
                }
                else if (_linkClicks == 1)
                {
                    clicks = ui.Text("The link was pressed once.");
                }
                else
                {
                    clicks = ui.Text($"The link was pressed {_linkClicks} times.");
                }

                clicks.FontSize(Look.Small).TextColor(theme.MutedText);
            }
        }

        using (Card(ui, 4, "Wrapping", "Drag to change the width of the box below."))
        {
            using (ui.Row().Gap(16).AlignItems(Align.Center))
            {
                ui.Slider(_textWidth, label: "Width").Width(320);
                ui.Text($"{_textWidth.Value:0} px wide").FontSize(Look.Small).TextColor(theme.MutedText);
            }

            ColorF boxFill = theme.Accent.WithAlpha(theme.IsDark ? 0.08f : 0.05f);
            using (ui.Column()
                .Width((float)_textWidth.Value).Padding(16)
                .Fill(boxFill).Radius(Look.ControlRadius).Border(1, theme.Accent.WithAlpha(0.35f)))
            {
                ui.Text(Flowing).Wrap().LineHeight(1.5f);
            }
        }

        using (ui.Grid().Gap(16).Columns(2))
        {
            using (Card(ui, 1, "Alignment and truncation", "Start, centre and end, and a line too long for its box."))
            using (ui.Column().Gap(8))
            {
                ui.Text("Aligned to the start")
                    .FillWidth().Padding(10, 6)
                    .Fill(theme.Hover).Radius(8).TextAlign(TextAlign.Start);
                ui.Text("Centred")
                    .FillWidth().Padding(10, 6)
                    .Fill(theme.Hover).Radius(8).TextAlign(TextAlign.Center);
                ui.Text("Aligned to the end")
                    .FillWidth().Padding(10, 6)
                    .Fill(theme.Hover).Radius(8).TextAlign(TextAlign.End);
                ui.Text("A line far too long for the box it is in ends with an ellipsis, not off the edge")
                    .FillWidth().Padding(10, 6)
                    .Fill(theme.Hover).Radius(8).Ellipsis();
            }

            using (Card(ui, 2, "Selection", "Drag across, double-click a word, triple-click a paragraph, then Ctrl+C."))
            using (ui.Column().Gap(10).Selectable())
            {
                ui.Text("One selection can run across labels and paragraphs.").Bold().Wrap();
                ui.Text("Start dragging in this line and carry on into the next one: both are selected, " +
                        "and copying takes the text of each, in order.")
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
        using (ui.Grid().Gap(12).Columns(2))
        {
            for (int i = 0; i < Scripts.Length; i++)
            {
                ui.Text(Scripts[i], id: i + 1)
                    .TextDirection(TextDirection.Auto)
                    .Padding(12, 10)
                    .Fill(theme.Hover).Radius(Look.ControlRadius).FontSize(Look.Lead).Ellipsis();
            }
        }
    }

    [Command]
    private void PressLink() => _linkClicks++;
}
