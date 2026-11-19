// Text: the type scale, styles, rich paragraphs with links, selection, wrapping that follows a width you drag,
// alignment, truncation, and the world's scripts and emoji from the system's fonts.

using GpuCs;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class GalleryApp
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

    private void TextPage(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        Header(
            ui,
            "COMPONENTS",
            "Text",
            "Labels and paragraphs, shaped with HarfBuzz and drawn from a glyph atlas on the GPU. " +
            "Select any of it, follow its links, and drag to see it reflow.");

        using (Card(ui, 2, "Type scale", "The gallery's seven sizes, from the hero's display type down to captions."))
        using (ui.Column().Key(1).Gap(14).Begin())
        {
            for (int i = 0; i < TypeScale.Length; i++)
            {
                TypeStep step = TypeScale[i];
                using (ui.Row().Key(i + 1).Gap(16).AlignItems(Align.Center).Begin())
                {
                    ui.Text(step.Name).Key(1).Grow().Ellipsis().FontSize(step.Size).Bold(step.Bold).LineHeight(1.15f);
                    ui.Text($"{step.Size:0} px").Key(2).FontSize(Look.Caption).TextColor(theme.MutedText);
                }
            }
        }

        using (ui.Grid().Key(3).Columns(2).Gap(16).Begin())
        {
            using (Card(ui, 1, "Styles", "Weights, decorations and colours, alone or together."))
            using (ui.Column().Key(1).Gap(10).Begin())
            {
                ui.Text("Regular, the body of the page").Key(1);
                ui.Text("Semibold, for what matters").Key(2).Bold();
                ui.Text("Italic, for a word of emphasis").Key(3).Italic();
                ui.Text("Underlined, at the font's own line").Key(4).Underline();
                ui.Text("Struck out, but still there").Key(5).Strikethrough().TextColor(theme.MutedText);
                using (ui.Row().Key(6).Gap(14).WrapItems().Begin())
                {
                    ui.Text("Accent").Key(1).Bold().TextColor(theme.AccentText);
                    ui.Text("Success").Key(2).Bold().TextColor(theme.Success);
                    ui.Text("Warning").Key(3).Bold().TextColor(theme.Warning);
                    ui.Text("Error").Key(4).Bold().TextColor(theme.Error);
                    ui.Text("Muted").Key(5).Bold().TextColor(theme.MutedText);
                }
            }

            using (Card(
                ui,
                2,
                "Rich paragraphs",
                "Runs of different styles in one paragraph, wrapped as one. Links are spans that click."))
            {
                using (ui.Paragraph().Key(1).Wrap().LineHeight(1.55f).Begin())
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
                    ui.Span("colour").TextColor(theme.AccentText).Bold();
                    ui.Span(" and ");
                    ui.Span("a link that you can press").Underline().TextColor(theme.AccentText)
                        .OnClick(new Msg(Act.Link));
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
            using (ui.Row().Key(1).Gap(16).AlignItems(Align.Center).Begin())
            {
                ui.Slider(_textWidth, new Msg(Act.TextWidth)).Key(1).Width(320).Label("Width");
                ui.Text($"{_textWidth.Value:0} px wide").Key(2).FontSize(Look.Small).TextColor(theme.MutedText);
            }
            ColorF boxFill = theme.Accent.WithAlpha(theme.IsDark ? 0.08f : 0.05f);
            using (ui.Column().Key(2)
                .Width((float)_textWidth.Value).Padding(16)
                .Radius(Look.ControlRadius).Fill(boxFill).Border(1, theme.Accent.WithAlpha(0.35f))
                .Begin())
                ui.Text(Flowing).Key(1).Wrap().LineHeight(1.5f);
        }

        using (ui.Grid().Key(5).Columns(2).Gap(16).Begin())
        {
            using (Card(ui, 1, "Alignment and truncation", "Start, centre and end, and a line too long for its box."))
            using (ui.Column().Key(1).Gap(8).Begin())
            {
                ui.Text("Aligned to the start").Key(1)
                    .FillWidth().Padding(10, 6)
                    .TextAlign(TextAlign.Start).Radius(8).Fill(theme.Hover);
                ui.Text("Centred").Key(2)
                    .FillWidth().Padding(10, 6)
                    .TextAlign(TextAlign.Center).Radius(8).Fill(theme.Hover);
                ui.Text("Aligned to the end").Key(3)
                    .FillWidth().Padding(10, 6)
                    .TextAlign(TextAlign.End).Radius(8).Fill(theme.Hover);
                ui.Text("A line far too long for the box it is in ends with an ellipsis, not off the edge").Key(4)
                    .FillWidth().Ellipsis().Padding(10, 6)
                    .Radius(8).Fill(theme.Hover);
            }

            using (Card(ui, 2, "Selection", "Drag across, double-click a word, triple-click a paragraph, then Ctrl+C."))
            using (ui.Column().Key(1).Gap(10).Selectable().Begin())
            {
                ui.Text("One selection can run across labels and paragraphs.").Key(1).Wrap().Bold();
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
        using (ui.Grid().Key(1).Columns(2).Gap(12).Begin())
        {
            for (int i = 0; i < Scripts.Length; i++)
            {
                ui.Text(Scripts[i]).Key(i + 1)
                    .Padding(12, 10).Ellipsis()
                    .FontSize(Look.Lead).Radius(Look.ControlRadius).Fill(theme.Hover);
            }
        }
    }

    private void UpdateText(Msg msg)
    {
        if (msg.Action == Act.Link)
            _linkClicks++;
    }
}
