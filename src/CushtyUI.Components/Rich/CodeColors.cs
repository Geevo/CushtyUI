using CushtyUI.Text;

namespace CushtyUI;

/// <summary>The colours code is highlighted in, one for each <see cref="CodeToken"/>.</summary>
public record struct CodeColors(
    ColorF Plain,
    ColorF Keyword,
    ColorF String,
    ColorF Number,
    ColorF Comment,
    ColorF Function,
    ColorF Type,
    ColorF Punctuation)
{
    /// <summary>GitHub's colours, light and dark, with the theme's text for plain code.</summary>
    public static CodeColors For(Theme theme) => theme.IsDark
        ? new(theme.Text, Rgb(0xff7b72), Rgb(0xa5d6ff), Rgb(0x79c0ff), Rgb(0x8b949e), Rgb(0xd2a8ff), Rgb(0xffa657),
            theme.MutedText)
        : new(theme.Text, Rgb(0xcf222e), Rgb(0x0a3069), Rgb(0x0550ae), Rgb(0x6e7781), Rgb(0x8250df), Rgb(0x953800),
            theme.MutedText);

    /// <summary>Operators (<c>=&gt;</c>, <c>*</c>); unset, they take <see cref="Punctuation"/>'s colour.</summary>
    public ColorF Operator { get; init; }

    /// <summary>Keys in data (JSON, YAML, TOML); unset, they take <see cref="Plain"/>'s colour.</summary>
    public ColorF Property { get; init; }

    /// <summary>
    /// <c>true</c>, <c>false</c> and <c>null</c> in data (JSON, YAML, TOML); unset, they take <see cref="Number"/>'s
    /// colour, as the literals they are.
    /// </summary>
    public ColorF Constant { get; init; }

    /// <summary>The colour for this kind of token.</summary>
    public readonly ColorF Of(CodeToken token) => token switch
    {
        CodeToken.Operator => Operator.A > 0 ? Operator : Punctuation,
        CodeToken.Property => Property.A > 0 ? Property : Plain,
        CodeToken.Constant => Constant.A > 0 ? Constant : Number,
        CodeToken.Keyword => Keyword,
        CodeToken.String => String,
        CodeToken.Number => Number,
        CodeToken.Comment => Comment,
        CodeToken.Function => Function,
        CodeToken.Type => Type,
        CodeToken.Punctuation => Punctuation,
        _ => Plain,
    };

    /// <summary>Whether explicit syntax colours have been configured.</summary>
    public readonly bool IsSet => Plain.A > 0;

    private static ColorF Rgb(uint rgb) => ColorF.FromRgb(rgb);
}
