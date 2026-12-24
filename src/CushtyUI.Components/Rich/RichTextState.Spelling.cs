namespace CushtyUI.Text;

public sealed partial class RichTextState
{
    // Inline code and code blocks aren't prose: their words are left alone.
    /// <inheritdoc/>
    protected override bool SkipsSpelling(int start, int end)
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
