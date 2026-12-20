using System.Runtime.CompilerServices;

namespace GpuCs.UI;

// What a screen reader is told of an element: its role, name, description, level and progress.
public readonly partial struct Element<TMsg> where TMsg : struct
{
    /// <summary>
    /// How deep the element is in what it belongs to, from 1, as a screen reader says it: a tree's row, a nested
    /// reply. A heading's is its <see cref="HeadingLevel"/>.
    /// </summary>
    public Element<TMsg> Level(int level)
    {
        SemanticsPart.Level = (byte)Math.Clamp(level, 1, byte.MaxValue);
        return this;
    }

    /// <summary>
    /// Makes the element a heading at a level, 1 to 6, as HTML's <c>h1</c> to <c>h6</c>: a screen reader names the
    /// level and moves between headings by it. Text with no role of its own becomes <see cref="Role.Heading"/>.
    /// </summary>
    public Element<TMsg> HeadingLevel(byte level)
    {
        SemanticsPart.Level = level;
        if (_ui.Semantics[Desc.Semantics].Role == UI.Role.None)
        {
            SemanticsPart.Role = UI.Role.Heading;
        }

        return this;
    }

    /// <summary>
    /// Sets the semantic progress value (0 to 1, or negative for indeterminate) for screen readers and layout checks.
    /// </summary>
    public Element<TMsg> ProgressValue(float value)
    {
        SemanticsPart.Role = UI.Role.ProgressBar;
        ControlPart.HasProgress = true;
        ControlPart.Progress = value;
        return this;
    }

    /// <summary>
    /// Sets what the element is for accessibility and tools, overriding the role worked out from how it was
    /// built. <paramref name="isChecked"/> is the state of a checkbox or switch. <see cref="Role.Decoration"/>
    /// leaves the element and its subtree out of the semantic tree.
    /// </summary>
    public Element<TMsg> Role(Role role, bool isChecked = false)
    {
        SemanticsPart.Role = role;
        ControlPart.Checked = isChecked;
        return this;
    }

    /// <summary>
    /// The element's accessible name, used instead of its text: for icon-only buttons, or a field described by
    /// a label elsewhere. Pass a string the app keeps (a literal or a field): it is stored, not copied.
    /// </summary>
    public Element<TMsg> Label(string label)
    {
        SemanticsPart.Label = label;
        SemanticsPart.LabelLength = 0;
        SemanticsPart.LabelIsFallback = false;
        return this;
    }

    /// <summary>
    /// The accessible name from a span, copied into this render: a name chosen between two, one formatted,
    /// <c>.Label(busy ? "Working" : Format($"Remove {name}"))</c>, allocates nothing while it stays the same.
    /// </summary>
    public Element<TMsg> Label(ReadOnlySpan<char> label)
    {
        int start = _ui.CharCount;
        _ui.AppendChars(label);
        ref ElementDesc<TMsg> desc = ref Desc;
        ref SemanticsDesc semantics = ref _ui.Semantics.Of(ref desc.Semantics, ref desc.Parts);
        semantics.Label = null;
        semantics.LabelStart = start;
        semantics.LabelLength = label.Length;
        semantics.LabelIsFallback = false;
        if (label.IsEmpty)
        {
            semantics.Label = "";
        }

        return this;
    }

    /// <summary>
    /// The accessible name with values in it, formatted into this render's text as <c>Text($"...")</c> is: an icon
    /// button's <c>.Label($"More options for {provider}")</c>, a row's <c>.Label($"{name}, {count} unread")</c>.
    /// It allocates nothing while it stays the same.
    /// </summary>
    public Element<TMsg> Label([InterpolatedStringHandlerArgument("")] ref UiTextHandler<TMsg> label) =>
        LabelAt(label.Start, _ui.CharCount - label.Start);

    // The accessible name already in this render's text, as a label formatted there was.
    internal Element<TMsg> LabelAt(int start, int length)
    {
        ref ElementDesc<TMsg> desc = ref Desc;
        ref SemanticsDesc semantics = ref _ui.Semantics.Of(ref desc.Semantics, ref desc.Parts);
        semantics.LabelStart = start;
        semantics.LabelLength = length;
        semantics.Label = length == 0 ? "" : null;
        semantics.LabelIsFallback = false;
        return this;
    }

    /// <summary>
    /// Marks words that are the same in every language, the person's own (a note's body, a name, a file's path) or
    /// a brand's, so <c>check untranslated</c> passes them and what is in it. It changes nothing on screen.
    /// </summary>
    public Element<TMsg> Untranslated()
    {
        SemanticsPart.Untranslated = true;
        return this;
    }

    /// <summary>
    /// Its words, and those of what is in it, are in another language than the window's, a BCP 47 tag
    /// (<c>"ar"</c>, <c>"sr-Latn"</c>): a quote, a name in its own script, a language picker's entries. It runs the
    /// way that language is written (an Arabic quote right to left in an English page), its letters are shaped as
    /// that language draws them, and a screen reader reads it in that language's voice.
    /// </summary>
    public Element<TMsg> Language(string language)
    {
        ArgumentNullException.ThrowIfNull(language);
        bool rightToLeft = AppLanguage.WritesRightToLeft(language);
        uint known = GpuCs.Text.TextLanguage.TagOf(language);
        uint shaping = known != 0 ? known : GpuCs.Text.TextLanguage.Default;
        GpuCs.Text.TextDirection direction = rightToLeft
            ? GpuCs.Text.TextDirection.RightToLeft
            : GpuCs.Text.TextDirection.LeftToRight;
        SemanticsPart.Language = language;
        Desc.Layout.Flow = rightToLeft ? Flow.RightToLeft : Flow.LeftToRight;
        Desc.Text.Language = shaping;
        Desc.Text.Direction = direction;
        ref ElementDesc<TMsg> text = ref TextDesc;
        text.Text.Language = shaping;
        text.Text.Direction = direction;
        return this;
    }

    /// <summary>
    /// The accessible name from a phrase of the app's, in the language shown: <c>.Label(Strings.RemoveNote(name))</c>.
    /// </summary>
    public Element<TMsg> Label(Phrase label)
    {
        int start = _ui.CharCount;
        _ui.AppendPhrase(label);
        ref ElementDesc<TMsg> desc = ref Desc;
        ref SemanticsDesc semantics = ref _ui.Semantics.Of(ref desc.Semantics, ref desc.Parts);
        semantics.LabelStart = start;
        semantics.LabelLength = _ui.CharCount - start;
        semantics.Label = semantics.LabelLength == 0 ? "" : null;
        semantics.LabelIsFallback = false;
        return this;
    }

    /// <summary>
    /// Named by another element's text (ARIA <c>aria-labelledby</c>): a setting's title for its slider or
    /// switch. The nearest element with that id counts: the first inside this one's parent, else inside its
    /// grandparent, and so on, so each copy of a component finds its own. <see cref="Label"/> wins.
    /// </summary>
    public Element<TMsg> LabelledBy(int id)
    {
        SemanticsPart.LabelledBy = ElementIds.Of(id);
        return this;
    }

    /// <inheritdoc cref="LabelledBy(int)"/>
    public Element<TMsg> LabelledBy(string id)
    {
        SemanticsPart.LabelledBy = ElementIds.Of(id);
        return this;
    }

    /// <summary>
    /// Described by another element's text (ARIA <c>aria-describedby</c>): the hint under a field, the
    /// explanation beside a switch. Found as <see cref="LabelledBy(int)"/> finds its element.
    /// </summary>
    public Element<TMsg> DescribedBy(int id)
    {
        SemanticsPart.DescribedBy = ElementIds.Of(id);
        return this;
    }

    /// <inheritdoc cref="DescribedBy(int)"/>
    public Element<TMsg> DescribedBy(string id)
    {
        SemanticsPart.DescribedBy = ElementIds.Of(id);
        return this;
    }

    /// <summary>
    /// What a screen reader says after the name and role, for a hint that isn't on screen. Beats
    /// <see cref="DescribedBy(int)"/>; without either, a tooltip describes the element.
    /// </summary>
    public Element<TMsg> Description(string description)
    {
        SemanticsPart.Description = description;
        return this;
    }
}
