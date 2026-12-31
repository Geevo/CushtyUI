using System.Text;

namespace CushtyUI.Imaging;

/// <summary>
/// One element of an SVG file: its name, its attributes, its children and the text straight inside it.
/// </summary>
internal sealed class SvgElement(string name)
{
    public string Name { get; } = name;
    public Dictionary<string, string> Attributes { get; } = new(StringComparer.Ordinal);
    public List<SvgElement> Children { get; } = [];

    /// <summary>What it's in, or null for the root.</summary>
    public SvgElement? Parent { get; private set; }

    public StringBuilder Text { get; } = new();

    public void Add(SvgElement child)
    {
        child.Parent = this;
        Children.Add(child);
    }

    public string? Get(string attribute)
    {
        return Attributes.GetValueOrDefault(attribute);
    }
}

/// <summary>
/// As much of XML as an SVG file uses: elements, attributes in either quote, text, comments, CDATA and the five
/// named and the numeric character references. A file is from outside, so it is read forgivingly and within
/// limits: what can't be read ends the reading with what there is, and nesting and count are capped.
/// </summary>
internal static class SvgXml
{
    private const int DeepestNesting = 64;
    private const int MostElements = 200_000;

    /// <summary>The root element, or null when the text holds none.</summary>
    public static SvgElement? Parse(string text)
    {
        var open = new List<SvgElement>();
        SvgElement? root = null;
        int elements = 0;
        int position = 0;
        while (position < text.Length)
        {
            int tag = text.IndexOf('<', position);
            if (tag < 0)
            {
                break;
            }

            if (open.Count > 0 && tag > position)
            {
                open[^1].Text.Append(Decode(text.AsSpan(position, tag - position)));
            }

            position = tag;
            ReadOnlySpan<char> rest = text.AsSpan(position);
            if (rest.StartsWith("<!--"))
            {
                position = After(text, "-->", position);
                continue;
            }

            if (rest.StartsWith("<![CDATA["))
            {
                int end = text.IndexOf("]]>", position, StringComparison.Ordinal);
                int contentStart = position + "<![CDATA[".Length;
                int contentEnd = end < 0 ? text.Length : end;
                if (open.Count > 0)
                {
                    open[^1].Text.Append(text, contentStart, contentEnd - contentStart);
                }

                position = end < 0 ? text.Length : end + 3;
                continue;
            }

            if (rest.StartsWith("<?"))
            {
                position = After(text, "?>", position);
                continue;
            }

            if (rest.StartsWith("<!"))
            {
                position = AfterDeclaration(text, position);
                continue;
            }

            if (rest.StartsWith("</"))
            {
                position = After(text, ">", position);
                if (open.Count > 0)
                {
                    open.RemoveAt(open.Count - 1);
                }

                continue;
            }

            SvgElement? element = ReadStartTag(text, ref position, out bool selfClosing);
            if (element == null || ++elements > MostElements)
            {
                break;
            }

            if (open.Count > 0)
            {
                open[^1].Add(element);
            }
            else
            {
                root ??= element;
            }

            if (!selfClosing && open.Count < DeepestNesting)
            {
                open.Add(element);
            }
        }

        return root;
    }

    private static int After(string text, string end, int from)
    {
        int found = text.IndexOf(end, from, StringComparison.Ordinal);
        return found < 0 ? text.Length : found + end.Length;
    }

    // A declaration such as DOCTYPE ends at its >, which is past any [ ... ] it holds.
    private static int AfterDeclaration(string text, int from)
    {
        int brackets = 0;
        for (int index = from; index < text.Length; index++)
        {
            char character = text[index];
            if (character == '[')
            {
                brackets++;
            }
            else if (character == ']')
            {
                brackets--;
            }
            else if (character == '>' && brackets <= 0)
            {
                return index + 1;
            }
        }

        return text.Length;
    }

    private static bool IsNameCharacter(char character)
    {
        return char.IsLetterOrDigit(character) || character is ':' or '-' or '_' or '.';
    }

    // <name attribute="value" ...> or .../>. Null where the tag is cut short.
    private static SvgElement? ReadStartTag(string text, ref int position, out bool selfClosing)
    {
        selfClosing = false;
        int at = position + 1;
        int nameStart = at;
        while (at < text.Length && IsNameCharacter(text[at]))
        {
            at++;
        }

        if (at == nameStart)
        {
            // A stray < that starts no tag: past it, as an element of no name that holds nothing.
            position = at;
            selfClosing = true;
            return new SvgElement("");
        }

        var element = new SvgElement(LocalName(text[nameStart..at]));
        while (at < text.Length)
        {
            while (at < text.Length && char.IsWhiteSpace(text[at]))
            {
                at++;
            }

            if (at >= text.Length)
            {
                return null;
            }

            if (text[at] == '>')
            {
                position = at + 1;
                return element;
            }

            if (text[at] == '/')
            {
                selfClosing = true;
                at++;
                continue;
            }

            int attributeStart = at;
            while (at < text.Length && IsNameCharacter(text[at]))
            {
                at++;
            }

            if (at == attributeStart)
            {
                at++;
                continue;
            }

            string attribute = LocalName(text[attributeStart..at]);
            while (at < text.Length && char.IsWhiteSpace(text[at]))
            {
                at++;
            }

            if (at >= text.Length || text[at] != '=')
            {
                continue;
            }

            at++;
            while (at < text.Length && char.IsWhiteSpace(text[at]))
            {
                at++;
            }

            if (at >= text.Length || text[at] is not ('"' or '\''))
            {
                continue;
            }

            char quote = text[at++];
            int valueEnd = text.IndexOf(quote, at);
            if (valueEnd < 0)
            {
                return null;
            }

            element.Attributes[attribute] = Decode(text.AsSpan(at, valueEnd - at));
            at = valueEnd + 1;
        }

        return null;
    }

    // xlink:href is href, svg:rect is rect: the prefixes SVG files use name no other vocabulary read here.
    private static string LocalName(string name)
    {
        int colon = name.LastIndexOf(':');
        return colon < 0 ? name : name[(colon + 1)..];
    }

    // Text with its character references replaced.
    private static string Decode(ReadOnlySpan<char> text)
    {
        if (!text.Contains('&'))
        {
            return text.ToString();
        }

        var decoded = new StringBuilder(text.Length);
        int at = 0;
        while (at < text.Length)
        {
            char character = text[at];
            int end = character == '&' ? text[at..].IndexOf(';') : -1;
            if (end is < 2 or > 10)
            {
                decoded.Append(character);
                at++;
                continue;
            }

            ReadOnlySpan<char> name = text.Slice(at + 1, end - 1);
            string? replaced = name switch
            {
                "amp" => "&",
                "lt" => "<",
                "gt" => ">",
                "quot" => "\"",
                "apos" => "'",
                _ => Numeric(name),
            };
            if (replaced == null)
            {
                decoded.Append(character);
                at++;
                continue;
            }

            decoded.Append(replaced);
            at += end + 1;
        }

        return decoded.ToString();
    }

    private static string? Numeric(ReadOnlySpan<char> name)
    {
        if (name.Length < 2 || name[0] != '#')
        {
            return null;
        }

        bool hex = name[1] is 'x' or 'X';
        ReadOnlySpan<char> digits = name[(hex ? 2 : 1)..];
        var style = hex ? System.Globalization.NumberStyles.AllowHexSpecifier : System.Globalization.NumberStyles.None;
        bool parsed = int.TryParse(digits, style, System.Globalization.CultureInfo.InvariantCulture, out int code);
        bool scalar = parsed && code is > 0 and <= 0x10FFFF && code is not (>= 0xD800 and <= 0xDFFF);
        return scalar ? char.ConvertFromUtf32(code) : null;
    }
}
