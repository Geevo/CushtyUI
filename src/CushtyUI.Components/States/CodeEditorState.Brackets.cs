using CushtyUI.Text;

namespace CushtyUI;

// Brackets and quotes: closed as they're opened, typed over, deleted together, and the pair at the caret found.
public sealed partial class CodeEditorState
{
    private const string Openers = "([{";
    private const string Closers = ")]}";

    // A bracket or quote typed. False leaves it to the field, which puts it in as any letter.
    private bool TypeBracket(char typed)
    {
        if (!ClosesBrackets)
        {
            return false;
        }

        bool quote = IsQuote(typed) && Language.Length > 0;
        int opens = Openers.IndexOf(typed);
        if (Editor.HasSelection)
        {
            return (quote || opens >= 0) && Surround(typed, quote ? typed : Closers[opens]);
        }

        if (TypeOver(typed) || ClosesBlock(typed))
        {
            return true;
        }

        return (quote || opens >= 0) && ClosesHere(typed, quote) && Pair(typed, quote ? typed : Closers[opens]);
    }

    // Round what's selected, which stays selected.
    private bool Surround(char opener, char closer)
    {
        int start = Editor.SelectionStart;
        Begin();
        Write([opener]);
        Write(Editor.SelectedText);
        Write([closer]);
        return Commit(start, Editor.SelectionEnd - start, Editor.Anchor + 1, Editor.Caret + 1);
    }

    private bool Pair(char opener, char closer)
    {
        int caret = Editor.Caret;
        if (!Editor.Replace(caret, 0, [opener, closer], caret + 1, caret + 1))
        {
            return false;
        }

        if (_closers.Count == MostClosers)
        {
            _closers.RemoveAt(0);
        }

        _closers.Add(Text.Length - (caret + 1));
        return true;
    }

    // Typing the closer the editor put in goes past it.
    private bool TypeOver(char typed)
    {
        if (!AtOwnCloser() || Text[Editor.Caret] != typed)
        {
            return false;
        }

        _closers.RemoveAt(_closers.Count - 1);
        Editor.MoveTo(Editor.Caret + 1);
        return true;
    }

    // The caret is just before a closer the editor put in. Those it has gone past are forgotten.
    private bool AtOwnCloser()
    {
        int caret = Editor.Caret;
        while (_closers.Count > 0)
        {
            int at = Text.Length - _closers[^1];
            if (at >= caret && at < Text.Length)
            {
                return at == caret && (Closers.Contains(Text[at]) || IsQuote(Text[at]));
            }

            _closers.RemoveAt(_closers.Count - 1);
        }

        return false;
    }

    // A closer typed first on its line goes back to the indent of the line that opened the block.
    private bool ClosesBlock(char typed)
    {
        int caret = Editor.Caret;
        int start = LineStart(caret);
        if (caret == start || !Closers.Contains(typed) || IndentEnd(start) < caret)
        {
            return false;
        }

        _highlighter.Update(Editor, Language);
        int opener = MatchBack(caret - 1, Openers[Closers.IndexOf(typed)], typed);
        if (opener < 0)
        {
            return false;
        }

        int opened = LineStart(opener);
        Begin();
        Write(Text[opened..Math.Min(opener, IndentEnd(opened))]);
        Write([typed]);
        int after = start + Written.Length;
        return Commit(start, caret - start, after, after);
    }

    // Whether an opener typed here is closed: not in a comment or up against a word, and a quote not after one either,
    // where it's an apostrophe or closes what's open.
    private bool ClosesHere(char typed, bool quote)
    {
        int caret = Editor.Caret;
        char next = caret < Text.Length ? Text[caret] : '\n';
        if (!char.IsWhiteSpace(next) && !Closers.Contains(next) && next is not (',' or ';' or ':'))
        {
            return false;
        }

        if (caret == 0)
        {
            return true;
        }

        char before = Text[caret - 1];
        if (quote && (char.IsLetterOrDigit(before) || before is '_' or '\\' || before == typed))
        {
            return false;
        }

        _highlighter.Update(Editor, Language);
        CodeToken inside = _highlighter.TokenAt(caret - 1);
        return inside != CodeToken.Comment && !(quote && inside == CodeToken.String && !IsQuote(before));
    }

    // Backspace between a pair the editor put in takes both, and in a line's indent goes back to the stop before.
    private bool DeleteIndentOrPair()
    {
        if (Editor.HasSelection || Editor.Caret == 0)
        {
            return false;
        }

        int caret = Editor.Caret;
        if (AtOwnCloser() && IsPair(Text[caret - 1], Text[caret]))
        {
            _closers.RemoveAt(_closers.Count - 1);
            return Editor.Replace(caret - 1, 2, default, caret - 1, caret - 1);
        }

        int start = LineStart(caret);
        int column = caret - start;
        if (column < 2 || Text[start..caret].ContainsAnyExcept(' '))
        {
            return false;
        }

        int stop = start + ((column - 1) / _indentSize * _indentSize);
        return Editor.Replace(stop, caret - stop, default, stop, stop);
    }

    private static bool IsQuote(char letter) => letter is '"' or '\'' or '`';

    private static bool IsPair(char opener, char closer)
    {
        int opens = Openers.IndexOf(opener);
        return opens >= 0 ? Closers[opens] == closer : opener == closer && IsQuote(opener);
    }

    // The pair at the caret, the bracket after it or else the one before.
    private void FindBrackets()
    {
        (int First, int Second) pair = (-1, -1);
        if (Focused && !Editor.HasSelection)
        {
            _highlighter.Update(Editor, Language);
            pair = PairAt(Editor.Caret);
            pair = pair.Second < 0 ? PairAt(Editor.Caret - 1) : pair;
        }

        _brackets.Clear();
        if (pair.Second >= 0)
        {
            _brackets.Add(new TextMatch(pair.First, 1));
            _brackets.Add(new TextMatch(pair.Second, 1));
        }
    }

    private (int First, int Second) PairAt(int at)
    {
        if (at < 0 || at >= Text.Length || !IsCode(at))
        {
            return (-1, -1);
        }

        char bracket = Text[at];
        int opens = Openers.IndexOf(bracket);
        if (opens >= 0)
        {
            return (at, MatchForward(at + 1, bracket, Closers[opens]));
        }

        int closes = Closers.IndexOf(bracket);
        int opener = closes < 0 ? -1 : MatchBack(at - 1, Openers[closes], bracket);
        return opener < 0 ? (-1, -1) : (opener, at);
    }

    private int MatchForward(int from, char opener, char closer)
    {
        int end = Math.Min(Text.Length, from + BracketReach);
        int depth = 0;
        for (int at = from; at < end; at++)
        {
            int next = Text[at..end].IndexOfAny(opener, closer);
            if (next < 0)
            {
                return -1;
            }

            at += next;
            if (!IsCode(at))
            {
                continue;
            }

            depth += Text[at] == opener ? 1 : -1;
            if (depth < 0)
            {
                return at;
            }
        }

        return -1;
    }

    private int MatchBack(int from, char opener, char closer)
    {
        int end = Math.Max(0, from - BracketReach);
        int depth = 0;
        for (int at = from; at >= end; at--)
        {
            int next = Text[end..(at + 1)].LastIndexOfAny(opener, closer);
            if (next < 0)
            {
                return -1;
            }

            at = end + next;
            if (!IsCode(at))
            {
                continue;
            }

            depth += Text[at] == closer ? 1 : -1;
            if (depth < 0)
            {
                return at;
            }
        }

        return -1;
    }

    // A bracket in a string or a comment pairs with nothing.
    private bool IsCode(int at) => _highlighter.TokenAt(at) is not (CodeToken.String or CodeToken.Comment);
}
