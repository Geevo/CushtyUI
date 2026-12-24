using System.Runtime.CompilerServices;
using CushtyUI.Text;

namespace CushtyUI;

public static partial class UiComponents
{
    /// <summary>
    /// A code editor: a multiline text field in the theme's monospace face, its code coloured as it's written, its
    /// lines numbered and long ones scrolling across, with the indents, brackets and line commands of
    /// <see cref="CodeEditorState"/>. It sends <paramref name="changed"/> after an edit, and shows
    /// <paramref name="placeholder"/>, dimmed, while it's empty. It takes a text field's settings: <c>ReadOnly()</c>,
    /// <c>TextMarks(problems)</c>, <c>Wrap()</c>, <c>LineNumbers(false)</c>, and <c>TextMatches(found, at)</c>, which
    /// takes the place of its matching brackets.
    /// </summary>
    private static Element<TMsg> CodeEditorCore<TMsg>(
        Ui<TMsg> ui,
        CodeEditorState state,
        TMsg changed,
        string? placeholder,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(state);
        state.Prepare();
        CodeColors syntax = CodeColors.For(ui.Theme);
        Span<ColorF> colors = stackalloc ColorF[CodeHighlighter.LookCount];
        for (int look = 0; look < colors.Length; look++)
        {
            colors[look] = syntax.Of(CodeHighlighter.TokenOf(look));
        }

        // It gives way to the room there is and scrolls: at its text's height a long file would all be drawn.
        return ui.TextField(
                state.Editor, placeholder, callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Control(state, changed)
            .Shrink()
            .Font(FontId.Monospace)
            .Wrap(false)
            .LineNumbers()
            .TextColors(state.Runs, colors)
            .TextMatches(state.Brackets);
    }
}
