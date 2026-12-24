using System;
using System.Text;

namespace CushtyUI.Analyzers;

/// <summary>
/// The pseudo languages, made from the source language at build time for a debug build: <c>pseudo</c>, each text
/// about 40% longer, its letters accented and the whole in brackets, <c>⟦Àdd ñöţé·····⟧</c>, so text past its box shows
/// and text that came from no key has no brackets; <c>pseudo-rtl</c> the same, written right to left.
/// </summary>
internal static class Pseudo
{
    public const string Long = "pseudo";

    public const string RightToLeft = "pseudo-rtl";

    // Right-to-left override and pop: the letters between are laid out from the right, as Arabic's are.
    private const char Override = '\u202E';
    private const char Pop = '\u202C';

    private const string Plain = "AaCcEeIiNnOoSsUuYyZzGgLlTtRrDdHh";
    private const string Accented = "ÅåÇçÉéÎîÑñÖöŠšÛûÝýŽžĜĝĻļŢţŘřĐđĤĥ";

    public static string? NameOf(string tag) => tag switch
    {
        Long => "Pseudo",
        RightToLeft => "Pseudo, right to left",
        _ => null,
    };

    public static bool IsRightToLeft(string tag) => tag == RightToLeft;

    /// <summary>The template's words made long, accented and bracketed; its holes (<c>{0:N0}</c>) kept.</summary>
    public static string Of(string template, bool rightToLeft)
    {
        var built = new StringBuilder(template.Length * 2);
        built.Append('⟦');
        if (rightToLeft)
        {
            built.Append(Override);
        }

        int letters = 0;
        for (int at = 0; at < template.Length; at++)
        {
            char letter = template[at];
            if ((letter == '{' || letter == '}') && at + 1 < template.Length && template[at + 1] == letter)
            {
                built.Append(letter).Append(letter);
                at++;
                continue;
            }

            if (letter == '{')
            {
                int close = template.IndexOf('}', at);
                built.Append(template, at, close - at + 1);
                at = close;
                continue;
            }

            int plain = Plain.IndexOf(letter);
            built.Append(plain < 0 ? letter : Accented[plain]);
            letters += char.IsLetterOrDigit(letter) ? 1 : 0;
        }

        // About 40% longer, as German and Finnish often are, at least one more.
        built.Append('·', Math.Max(1, ((letters * 2) + 4) / 5));
        if (rightToLeft)
        {
            built.Append(Pop);
        }

        built.Append('⟧');
        return built.ToString();
    }
}
