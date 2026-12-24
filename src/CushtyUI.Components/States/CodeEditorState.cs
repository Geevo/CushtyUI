using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI;

/// <summary>
/// App-owned state of a <c>CodeEditor</c>: keep one per open file and pass it on every render. The text is its
/// <see cref="Editor"/>'s, as a text field's is; this adds what writing code needs: colours for its
/// <see cref="Language"/>, new lines indented as the one before, brackets and quotes closed as they're opened, the
/// bracket matching the one at the caret, and commands on whole lines, each one undo.
/// </summary>
/// <remarks>
/// Tab indents and Shift+Tab outdents. Ctrl+M gives Tab back to moving the focus, and again to indenting
/// (Ctrl+Shift+M on a Mac), so the keyboard is never stuck in the editor. Ctrl+/ comments lines out or in, Ctrl+] and
/// Ctrl+[ indent and outdent them, Alt+Up and Alt+Down move them, with Shift copy them, and Ctrl+Shift+K deletes them.
/// </remarks>
public sealed partial class CodeEditorState : ControlState
{
    // Closing brackets the editor put in are remembered this many deep, to be typed over.
    private const int MostClosers = 64;

    // How far from the caret the matching bracket is looked for, so a key in a long file costs no more.
    private const int BracketReach = 100_000;

    private readonly CodeHighlighter _highlighter = new();
    private readonly List<TextMatch> _brackets = [];

    // Closers the editor put in, the innermost last: how far each is from the text's end, which typing before it keeps.
    private readonly List<int> _closers = [];
    private int _indentSize = 4;
    private bool _indentWithTabs;
    private string _indent = "    ";
    private (int Caret, int Anchor) _described; // where they were when the window was last described

    /// <summary>An editor with this code in it and the caret at its start.</summary>
    /// <param name="text">The code to start with; its line breaks become <c>\n</c>.</param>
    /// <param name="language">
    /// What it's written in, as a Markdown fence names it (<c>cs</c>, <c>ts</c>, <c>python</c>, <c>json</c>); empty
    /// for plain text.
    /// </param>
    public CodeEditorState(string text = "", string language = "")
    {
        Language = language;
        SetText(text);
    }

    /// <summary>The text, caret, selection and undo.</summary>
    public TextEditor Editor { get; } = new() { Multiline = true };

    /// <summary>The code as it stands.</summary>
    public ReadOnlySpan<char> Text => Editor.Text;

    /// <summary>What the code is written in, for its colours and its comments; empty for plain text.</summary>
    public string Language { get; set; }

    /// <summary>How many spaces an indent is, 1 to 16; 4 unless set.</summary>
    public int IndentSize
    {
        get => _indentSize;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 16);
            _indentSize = value;
            _indent = _indentWithTabs ? "\t" : new string(' ', value);
        }
    }

    /// <summary>An indent is a tab, not spaces.</summary>
    public bool IndentWithTabs
    {
        get => _indentWithTabs;
        set
        {
            _indentWithTabs = value;
            _indent = value ? "\t" : new string(' ', _indentSize);
        }
    }

    /// <summary>
    /// A bracket or quote typed puts in the one that closes it, or goes round what is selected. On unless set.
    /// </summary>
    public bool ClosesBrackets { get; set; } = true;

    /// <summary>Tab moves the focus out of the editor, as in any field, and indents nothing; Ctrl+M turns it.</summary>
    public bool TabMovesFocus { get; set; }

    /// <summary>
    /// The caret's line, the first being 1. The window renders as the caret moves, so a status bar can show it.
    /// </summary>
    public int Line => Text[..Editor.Caret].Count('\n') + 1;

    /// <summary>The caret's place in its line, 1 before its first character.</summary>
    public int Column => Editor.Caret - LineStart(Editor.Caret) + 1;

    internal StyledRunList Runs => _highlighter.Runs;

    internal List<TextMatch> Brackets => _brackets;

    /// <summary>
    /// Opens another text: the caret goes to its start, its line breaks become <c>\n</c> and there's nothing to undo.
    /// </summary>
    public void SetText(ReadOnlySpan<char> text)
    {
        if (text.Contains('\r'))
        {
            char[] code = text.ToArray();
            int length = TextEditor.NormalizeNewlines(code);
            text = code.AsSpan(0, length);
        }

        Editor.SetText(text);
        Editor.MoveTo(0);
        _closers.Clear();
    }

    // As it's described: the colours and the brackets of the text as it is now.
    internal void Prepare()
    {
        _described = (Editor.Caret, Editor.Anchor);
        _highlighter.Update(Editor, Language);
        FindBrackets();
    }

    /// <inheritdoc/>
    protected override void OnEdited()
    {
        Redraw();
        Send();
    }

    // The brackets follow the caret, and so does a page showing its line and column. A key that types comes here too,
    // before its letter, having moved nothing.
    /// <inheritdoc/>
    protected override void OnCaretMoved()
    {
        if ((Editor.Caret, Editor.Anchor) != _described)
        {
            Redraw();
        }
    }

    /// <inheritdoc/>
    protected override void OnFocus() => Redraw();

    /// <inheritdoc/>
    protected override bool OnKey(int key, KeyModifiers modifiers)
    {
        // What an input method composes, and an open list of suggestions, have their keys first.
        if (Editor.ReadOnly || Editor.Suggesting || !Editor.Preedit.IsEmpty)
        {
            return false;
        }

        bool shift = (modifiers & KeyModifiers.Shift) != 0;
        bool command = (modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) != 0;
        bool alt = (modifiers & KeyModifiers.Alt) != 0;
        if (command && !alt && key == 'm' && shift == KeyChord.MacStyle)
        {
            TabMovesFocus = !TabMovesFocus;
            Redraw();
            return true;
        }

        int version = Editor.TextVersion;
        bool used = (command, alt) switch
        {
            (false, false) => WritingKey(key, shift),
            (true, false) => CommandKey(key, shift),
            (false, true) => LineKey(key, shift),
            _ => false, // Ctrl+Alt is AltGr, which types
        };
        return used && Tell(version);
    }

    /// <inheritdoc/>
    protected override bool OnTyping(ReadOnlySpan<char> text)
    {
        int version = Editor.TextVersion;
        return text.Length == 1 && !Editor.ReadOnly && TypeBracket(text[0]) && Tell(version);
    }

    // The keys that write: those of a text field, with the code's indents and brackets kept.
    private bool WritingKey(int key, bool shift) => key switch
    {
        Keys.Enter or Keys.KeypadEnter => BreakLine(),
        Keys.Tab when !TabMovesFocus => shift ? OutdentLines() || true : Indent(), // Tab stays here either way
        Keys.Backspace when !shift => DeleteIndentOrPair(),
        _ => false,
    };

    private bool CommandKey(int key, bool shift) => key switch
    {
        '/' when !shift => ToggleComment(),
        ']' when !shift => IndentLines(),
        '[' when !shift => OutdentLines(),
        'k' when shift => DeleteLines(),
        _ => false,
    };

    private bool LineKey(int key, bool shift) => key switch
    {
        Keys.Up => shift ? CopyLinesUp() : MoveLinesUp(),
        Keys.Down => shift ? CopyLinesDown() : MoveLinesDown(),
        _ => false,
    };

    // Shows what a key did, and sends the command if the text isn't the version it was.
    private bool Tell(int version)
    {
        Redraw();
        if (Editor.TextVersion != version)
        {
            Send();
        }

        return true;
    }
}
