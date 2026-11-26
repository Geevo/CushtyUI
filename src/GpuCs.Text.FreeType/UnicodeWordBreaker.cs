using GpuCs.Text;

namespace GpuCs.Text.FreeType;

/// <summary>
/// Word boundaries by UAX #29 through libunibreak's <c>set_wordbreaks_utf16</c>, so <c>don't</c> and <c>3.14</c>
/// are one word and a Devanagari vowel sign stays in its word. The scripts written without spaces between words
/// (Thai, Lao, Khmer, Myanmar, Chinese and Japanese) take their boundaries from ICU's dictionaries, which UAX #29
/// leaves to an implementation: 東京タワー is 東京 and タワー. Installed as <see cref="WordBoundaries.Breaker"/> when
/// the first shaper is made.
/// </summary>
internal sealed unsafe class UnicodeWordBreaker : IWordBreaker
{
    // Chinese and Japanese, one dictionary for both in ICU, after the line breaker's four.
    private const int ChineseJapanese = 5;

    [ThreadStatic]
    private static nint s_iterator;

    [ThreadStatic]
    private static bool s_iteratorFailed;

    public void FindBreaks(ReadOnlySpan<char> text, Span<byte> breaks)
    {
        if (breaks.Length < text.Length)
        {
            throw new ArgumentException("Needs a byte for each character of the text.", nameof(breaks));
        }

        if (text.IsEmpty)
        {
            return;
        }

        fixed (char* chars = text)
        fixed (byte* breakBytes = breaks)
        {
            UniBreak.SetWordBreaksUtf16(chars, (nuint)text.Length, null, breakBytes);
        }

        for (int i = 0; i < text.Length; i++)
        {
            breaks[i] = (byte)(breaks[i] == UniBreak.WordBreak ? 1 : 0);
        }

        DictionaryBreaks(text, breaks);
    }

    private static int Script(char character)
    {
        int script = HarfBuzzShaper.DictionaryScript(character);
        if (script != 0)
        {
            return script;
        }

        bool chineseJapanese = character is (>= '\u3400' and <= '\u4DBF') or (>= '\u4E00' and <= '\u9FFF')
            or (>= '\uF900' and <= '\uFAFF') or (>= '\u3041' and <= '\u30FF') or '\u3005' or '\u3006';
        return chineseJapanese ? ChineseJapanese : 0;
    }

    // Each run of one of these scripts is given to ICU on its own, its boundaries taking the place of libunibreak's.
    private static void DictionaryBreaks(ReadOnlySpan<char> text, Span<byte> breaks)
    {
        for (int i = 0; i < text.Length;)
        {
            int script = Script(text[i]);
            if (script == 0)
            {
                i++;
                continue;
            }

            int start = i;
            while (i < text.Length && Script(text[i]) == script)
            {
                i++;
            }

            int length = i - start;
            if (length >= 2 && Iterator() is var iterator and not 0)
            {
                RunBreaks(iterator, text, start, length, breaks);
            }
        }
    }

    private static void RunBreaks(nint iterator, ReadOnlySpan<char> text, int start, int length, Span<byte> breaks)
    {
        fixed (char* chars = text)
        {
            if (!Icu.SetText(iterator, chars + start, length))
            {
                return;
            }

            breaks.Slice(start, length - 1).Clear();
            breaks[start + length - 1] = 1;
            Icu.First(iterator);
            for (int at = Icu.Next(iterator); at != Icu.UbrkDone && at < length; at = Icu.Next(iterator))
            {
                if (at > 0)
                {
                    breaks[start + at - 1] = 1;
                }
            }

            Icu.SetText(iterator, null, 0); // don't keep a pointer into unpinned memory
        }
    }

    // One iterator a thread, opened on its first such run and kept for the thread's life.
    private static nint Iterator()
    {
        if (s_iterator == 0 && !s_iteratorFailed)
        {
            s_iterator = Icu.Available ? Icu.OpenWordIterator() : 0;
            s_iteratorFailed = s_iterator == 0;
        }

        return s_iterator;
    }
}
