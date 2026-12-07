// Text: the type scale, styles, rich paragraphs with links, selection, wrapping that follows a width you drag,
// alignment, truncation, and the world's scripts and emoji from the system's fonts.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class TextPage : GalleryView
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

    protected override void Render()
    {
        Header(
            "COMPONENTS",
            "Text",
            "Labels and paragraphs, shaped with HarfBuzz and drawn from a glyph atlas on the GPU. " +
            "Select any of it, follow its links, and drag to see it reflow.");

        using (Card(2, "Type scale", "The gallery's seven sizes, from the hero's display type down to captions."))
        using (Column().Gap(14))
        {
            for (int i = 0; i < TypeScale.Length; i++)
            {
                TypeStep step = TypeScale[i];
                using (Row(id: i + 1).Gap(16).ItemsCenter())
                {
                    Text(step.Name).Grow().FontSize(step.Size).Ellipsis().LineHeight(1.15f).Bold(step.Bold);
                    Text($"{step.Size:0} px").FontSize(Look.Caption).TextColor(Colors.MutedText);
                }
            }
        }

        using (Grid().Gap(16).Columns(2))
        {
            using (Card(1, "Styles", "Weights, decorations and colours, alone or together."))
            using (Column().Gap(10))
            {
                Text("Regular, the body of the page");
                Text("Semibold, for what matters").Bold();
                Text("Italic, for a word of emphasis").Italic();
                Text("Underlined, at the font's own line").Underline();
                Text("Struck out, but still there").TextColor(Colors.MutedText).Strikethrough();
                using (Row().Gap(14).WrapItems())
                {
                    Text("Accent").Bold().TextColor(Colors.AccentText);
                    Text("Success").Bold().TextColor(Colors.Success);
                    Text("Warning").Bold().TextColor(Colors.Warning);
                    Text("Error").Bold().TextColor(Colors.Error);
                    Text("Muted").Bold().TextColor(Colors.MutedText);
                }
            }

            using (Card(
                2,
                "Rich paragraphs",
                "Runs of different styles in one paragraph, wrapped as one. Links are spans that click."))
            {
                using (Paragraph().Wrap().LineHeight(1.55f))
                {
                    Span("A paragraph can mix ");
                    Span("bold").Bold();
                    Span(", ");
                    Span("italic").Italic();
                    Span(", ");
                    Span("larger").FontSize(Look.Heading).Bold();
                    Span(" and ");
                    Span("smaller").FontSize(Look.Caption);
                    Span(" text, ");
                    Span("colour").Bold().TextColor(Colors.AccentText);
                    Span(" and ");
                    Span("a link that you can press")
                        .TextColor(Colors.AccentText)
                        .OnClick(PressLinkCommand).Underline();
                    Span(", all on shared baselines.");
                }

                Element<Command> clicks;
                if (_linkClicks == 0)
                {
                    clicks = Text("The link hasn't been pressed.");
                }
                else if (_linkClicks == 1)
                {
                    clicks = Text("The link was pressed once.");
                }
                else
                {
                    clicks = Text($"The link was pressed {_linkClicks} times.");
                }

                clicks.FontSize(Look.Small).TextColor(Colors.MutedText);
            }
        }

        using (Card(4, "Wrapping", "Drag to change the width of the box below."))
        {
            using (Row().Gap(16).ItemsCenter())
            {
                Slider(_textWidth, label: "Width").Width(320);
                Text($"{_textWidth.Value:0} px wide").FontSize(Look.Small).TextColor(Colors.MutedText);
            }

            ColorF boxFill = Colors.Accent.WithAlpha(Colors.IsDark ? 0.08f : 0.05f);
            using (Column()
                .Width((float)_textWidth.Value).Pad(16)
                .Fill(boxFill).Radius(Look.ControlRadius).Border(1, Colors.Accent.WithAlpha(0.35f)))
            {
                Text(Flowing).Wrap().LineHeight(1.5f);
            }
        }

        using (Grid().Gap(16).Columns(2))
        {
            using (Card(1, "Alignment and truncation", "Start, centre and end, and a line too long for its box."))
            using (Column().Gap(8))
            {
                Text("Aligned to the start")
                    .FillWidth().Pad(10, 6)
                    .Fill(Colors.Hover).Radius(8).TextAlign(TextAlign.Start);
                Text("Centred")
                    .FillWidth().Pad(10, 6)
                    .Fill(Colors.Hover).Radius(8).TextAlign(TextAlign.Center);
                Text("Aligned to the end")
                    .FillWidth().Pad(10, 6)
                    .Fill(Colors.Hover).Radius(8).TextAlign(TextAlign.End);
                Text("A line far too long for the box it is in ends with an ellipsis, not off the edge")
                    .FillWidth().Pad(10, 6)
                    .Fill(Colors.Hover).Radius(8).Ellipsis();
            }

            using (Card(
                2,
                "Selection",
                "Drag across, double-click a word, triple-click a paragraph, then Ctrl+C."))
            using (Column().Gap(10).Selectable())
            {
                Text("One selection can run across labels and paragraphs.").Bold().Wrap();
                Text("Start dragging in this line and carry on into the next one: both are selected, " +
                        "and copying takes the text of each, in order.")
                    .Wrap()
                    .LineHeight(1.5f).TextColor(Colors.MutedText);
            }
        }

        using (Card(
            6,
            "Every script",
            "Fonts the system has fill in what the app's own font lacks: right to left, complex scripts, CJK " +
            "and colour emoji."))
        using (Grid().Gap(12).Columns(2))
        {
            for (int i = 0; i < Scripts.Length; i++)
            {
                Text(Scripts[i], id: i + 1)
                    .TextDirection(TextDirection.Auto)
                    .Pad(12, 10)
                    .Fill(Colors.Hover).Radius(Look.ControlRadius).FontSize(Look.Lead).Ellipsis();
            }
        }
    }

    [Command]
    private void PressLink() => _linkClicks++;
}
