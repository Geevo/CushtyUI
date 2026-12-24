namespace CushtyUI.Text;

/// <summary>
/// What a text field asks about spelling. <c>SpellChecker</c>, in CushtyUI.Components, reads Hunspell dictionaries; a
/// platform's own checker (Windows, macOS) or a test's fake can stand in. Called on the app thread.
/// </summary>
public interface ISpellChecker
{
    /// <summary>
    /// True if <paramref name="word"/> is spelled right (or there is nothing to check it against). Must not allocate.
    /// </summary>
    bool Check(ReadOnlySpan<char> word);

    /// <summary>Up to <paramref name="max"/> words <paramref name="word"/> might have meant, best first.</summary>
    string[] Suggest(ReadOnlySpan<char> word, int max = 5);

    /// <summary>Characters besides letters that belong inside a word (an apostrophe, say).</summary>
    ReadOnlySpan<char> WordChars { get; }

    /// <summary>
    /// Goes up whenever answers may have changed (a word learned or ignored, a dictionary loaded), so fields check
    /// again.
    /// </summary>
    int Version { get; }

    /// <summary>
    /// Raised, on any thread, when answers change with nothing else going on, such as dictionaries that finish
    /// loading: a window wakes for it. A checker whose answers only change in a command needs none.
    /// </summary>
    event Action? Changed
    {
        add { }
        remove { }
    }
}
