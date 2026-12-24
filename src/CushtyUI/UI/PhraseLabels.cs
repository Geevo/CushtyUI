namespace CushtyUI;

/// <summary>
/// Where a phrase given as a label is written until its element is made: turned into a <see cref="UiLabel{TMsg}"/>,
/// it doesn't know which window's text it belongs in. One a thread, used round and round.
/// </summary>
internal sealed class PhraseLabels
{
    // Written from the start again past this: far more than the labels of one call and the calls in its arguments
    // come to.
    private const int Room = 2048;

    [ThreadStatic]
    private static PhraseLabels? s_current;

    // Whole from the start, so it isn't grown as it's first gone round; only a phrase longer than half of it does.
    private char[] _text = new char[Room * 2];
    private int _next;

    public static PhraseLabels Current => s_current ??= new PhraseLabels();

    /// <summary>Writes the phrase, its length before it, and says where.</summary>
    public int Write(scoped in Phrase phrase)
    {
        if (_next > Room)
        {
            _next = 0;
        }

        int start = _next;
        int written;
        while (start + 1 >= _text.Length || !phrase.TryFormat(_text.AsSpan(start + 1), out written))
        {
            Array.Resize(ref _text, _text.Length * 2);
        }

        _text[start] = (char)Math.Min(written, char.MaxValue);
        _next = start + 1 + written;
        return start;
    }

    public ReadOnlySpan<char> Read(int start) => _text.AsSpan(start + 1, _text[start]);
}
