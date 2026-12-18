namespace GpuCs.UI;

/// <summary>
/// The language the app shows, for every window: a page reads and sets it as a bare <c>Language</c>. Setting it
/// shows each <c>Strings</c> class's words in the language that best matches, and every window renders again.
/// </summary>
public static class AppLanguage
{
    private static readonly Lock Books = new();
    private static StringBook[] s_books = [];
    private static string? s_current;

    /// <summary>
    /// The language asked for, a tag such as <c>fr</c> or <c>pt-BR</c>; before one is, the source language of the
    /// first <c>Strings</c> class the app used, or <c>en</c>.
    /// </summary>
    public static string Current
    {
        get
        {
            if (s_current != null)
            {
                return s_current;
            }

            StringBook[] books = s_books;
            return books.Length > 0 ? books[0].Languages[0].Tag : "en";
        }
    }

    /// <summary>Counts the changes of language: a window whose render saw another renders again.</summary>
    public static int Version { get; private set; }

    /// <summary>
    /// Shows the app in a language: each <c>Strings</c> class's best match for it (<c>fr</c>'s words for
    /// <c>fr-CA</c>), its source language where it has none. Every window renders again.
    /// </summary>
    public static void Set(string tag)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        string normal = tag.Trim().Replace('_', '-');
        if (string.Equals(normal, s_current, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        StringBook[] books;
        lock (Books)
        {
            s_current = normal;
            books = s_books;
        }

        foreach (StringBook book in books)
        {
            book.Use(normal);
        }

        Version++;
    }

    /// <summary>Every language some <c>Strings</c> class the app has used ships, each once, sources first.</summary>
    public static IReadOnlyList<LanguageInfo> Shipped
    {
        get
        {
            var shipped = new List<LanguageInfo>();
            foreach (StringBook book in s_books)
            {
                foreach (LanguageInfo language in book.Languages)
                {
                    if (!shipped.Exists(known => string.Equals(known.Tag, language.Tag, StringComparison.Ordinal)))
                    {
                        shipped.Add(language);
                    }
                }
            }

            return shipped;
        }
    }

    internal static void Register(StringBook book)
    {
        string? current;
        lock (Books)
        {
            s_books = [.. s_books, book];
            current = s_current;
        }

        if (current != null)
        {
            book.Use(current);
        }
    }

    /// <summary>
    /// Which of <paramref name="languages"/> best shows <paramref name="tag"/>: the same tag, then the language without
    /// its region (<c>fr</c> for <c>fr-CA</c>), then another region of it (<c>pt-PT</c> for <c>pt-BR</c>), else the
    /// first (the source).
    /// </summary>
    public static int Match(string tag, ReadOnlySpan<LanguageInfo> languages)
    {
        for (int i = 0; i < languages.Length; i++)
        {
            if (string.Equals(languages[i].Tag, tag, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        ReadOnlySpan<char> language = Base(tag);
        for (int i = 0; i < languages.Length; i++)
        {
            if (languages[i].Tag.AsSpan().Equals(language, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        for (int i = 0; i < languages.Length; i++)
        {
            if (Base(languages[i].Tag).Equals(language, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return 0;
    }

    private static ReadOnlySpan<char> Base(string tag)
    {
        int dash = tag.IndexOf('-');
        return dash < 0 ? tag : tag.AsSpan(0, dash);
    }
}
