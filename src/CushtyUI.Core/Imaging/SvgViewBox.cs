using System.Globalization;
using System.Text;

namespace CushtyUI.Imaging;

/// <summary>
/// SVG that states its size but no viewBox. Browsers take percentages (a background <c>rect width="100%"</c>, as
/// mail often draws) against the stated size; SDL3_image's nanosvg takes them against the viewBox, finds none and
/// draws nothing. Giving such an SVG the viewBox its size implies draws it as a browser does.
/// </summary>
public static class SvgViewBox
{
    /// <summary>The SVG with <c>viewBox="0 0 width height"</c> added, or null when it isn't SVG, already has a
    /// viewBox, or doesn't state its width and height in plain numbers or px.</summary>
    public static byte[]? Add(ReadOnlySpan<byte> data)
    {
        int open = data.IndexOf("<svg"u8);
        if (open < 0 || open > 4096)
        {
            return null;
        }

        int close = data[open..].IndexOf((byte)'>');
        if (close < 0)
        {
            return null;
        }

        ReadOnlySpan<byte> tag = data.Slice(open, close);
        if (tag.IndexOf("viewBox"u8) >= 0)
        {
            return null;
        }

        if (!Number(tag, " width="u8, out float width) || !Number(tag, " height="u8, out float height))
        {
            return null;
        }

        byte[] insert = Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture,
            $" viewBox=\"0 0 {width} {height}\""));
        int at = open + 4;
        var result = new byte[data.Length + insert.Length];
        data[..at].CopyTo(result);
        insert.CopyTo(result.AsSpan(at));
        data[at..].CopyTo(result.AsSpan(at + insert.Length));
        return result;
    }

    // An attribute's value in plain numbers or px: width="600", width='600px'.
    private static bool Number(ReadOnlySpan<byte> tag, ReadOnlySpan<byte> name, out float value)
    {
        value = 0;
        int at = tag.IndexOf(name);
        if (at < 0 || at + name.Length >= tag.Length)
        {
            return false;
        }

        ReadOnlySpan<byte> rest = tag[(at + name.Length)..];
        byte quote = rest[0];
        if (quote != '"' && quote != '\'')
        {
            return false;
        }

        int end = rest[1..].IndexOf(quote);
        if (end < 0)
        {
            return false;
        }

        ReadOnlySpan<byte> text = rest.Slice(1, end);
        if (text.EndsWith("px"u8))
        {
            text = text[..^2];
        }

        return float.TryParse(Encoding.ASCII.GetString(text), NumberStyles.Float, CultureInfo.InvariantCulture,
            out value)
            && value > 0;
    }
}
