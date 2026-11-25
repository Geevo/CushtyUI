namespace GpuCs.Text;

public sealed partial class RichTextState
{
    // Spellchecking: the misspelled words, kept by the editor showing this state when it is marked Spellcheck.
    internal SpellMarks? SpellMarks;

    // Inline code and code blocks aren't prose: their words are left alone.
    internal bool IsCode(int start, int end)
    {
        if (start >= Length)
        {
            return false;
        }

        if (Block(BlockOf(start)).Kind == RichBlockKind.Code)
        {
            return true;
        }

        for (int i = start; i < end; i++)
        {
            if ((MarksAt(i) & RichMark.Code) != 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The misspelled word at (or just before) <paramref name="index"/>, with up to five suggestions; null if that
    /// word is spelled right, or the editor isn't checked.
    /// </summary>
    public Misspelling? SpellingAt(int index)
    {
        if (SpellMarks?.Checker is not { } checker)
        {
            return null;
        }

        int mark = SpellMarks.MarkAt(index);
        if (mark < 0)
        {
            return null;
        }

        int markStart = SpellMarks.StartOf(mark), markEnd = SpellMarks.EndOf(mark);
        if (markEnd > Length)
        {
            return null;
        }

        ReadOnlySpan<char> word = Text[markStart..markEnd];
        return new Misspelling(markStart, markEnd, word.ToString(), checker.Suggest(word));
    }

    /// <summary>
    /// Replaces a misspelled word with <paramref name="replacement"/> (a suggestion), keeping its marks, as one undo
    /// step.
    /// </summary>
    public void ReplaceSpelling(in Misspelling misspelling, string replacement)
    {
        if (misspelling.End > Length || !Text[misspelling.Start..misspelling.End].SequenceEqual(misspelling.Word))
        {
            return;
        }

        Select(misspelling.Start, misspelling.End);
        Insert(replacement);
        _coalesce = Coalesce.None;
    }
}
