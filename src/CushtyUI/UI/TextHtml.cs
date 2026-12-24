using System.Text;
using CushtyUI.Text;

namespace CushtyUI;

/// <summary>Writes a page's text as HTML, for the clipboard.</summary>
internal static class TextHtml
{
    /// <summary>
    /// Adds text in one look: bold and italic from the four default fonts, underline and strikethrough from
    /// <paramref name="decoration"/>, and what HTML reads as its own escaped.
    /// </summary>
    public static void Append(StringBuilder html, ReadOnlySpan<char> text, FontId font, TextDecoration decoration)
    {
        bool bold = font == FontId.Bold || font == FontId.BoldItalic;
        bool italic = font == FontId.Italic || font == FontId.BoldItalic;
        bool underlined = (decoration & TextDecoration.Underline) != 0;
        bool struck = (decoration & TextDecoration.Strikethrough) != 0;
        html.Append(bold ? "<b>" : "");
        html.Append(italic ? "<i>" : "");
        html.Append(underlined ? "<u>" : "");
        html.Append(struck ? "<s>" : "");
        foreach (char character in text)
        {
            switch (character)
            {
                case '&':
                    html.Append("&amp;");
                    break;
                case '<':
                    html.Append("&lt;");
                    break;
                case '>':
                    html.Append("&gt;");
                    break;
                case '\n':
                    html.Append("<br>");
                    break;
                default:
                    html.Append(character);
                    break;
            }
        }

        html.Append(struck ? "</s>" : "");
        html.Append(underlined ? "</u>" : "");
        html.Append(italic ? "</i>" : "");
        html.Append(bold ? "</b>" : "");
    }
}
