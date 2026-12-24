namespace CushtyUI;

/// <summary>
/// An element being described this render: a leaf (<c>Text(...)</c>, <c>Button(...)</c>) or a container's settings.
/// A container (<c>Row()</c>, <c>Card()</c>) is a <see cref="Container{TMsg}"/>, open as it's made and closed at the
/// end of the <c>using</c> round it; an element doesn't open, so it goes in no <c>using</c>.
/// </summary>
public readonly partial struct Element<TMsg> where TMsg : struct
{
    private readonly Ui<TMsg> _ui;

    internal Element(Ui<TMsg> ui, int index)
    {
        _ui = ui;
        Index = index;
    }

    private ref ElementDesc<TMsg> Desc => ref _ui.Items[Index];

    // The element's parts, to set: each is made by the first setting of it (Ui.Parts.cs).
    private ref HandlerDesc<TMsg> HandlersPart => ref _ui.Handlers.Of(ref Desc.Handlers, ref Desc.Parts);
    private ref InputDesc<TMsg> InputPart => ref _ui.Inputs.Of(ref Desc.Input, ref Desc.Parts);
    private ref PaintExtras ExtrasPart => ref _ui.Extras.Of(ref Desc.Extras, ref Desc.Parts);
    private ref ScopeDesc<TMsg> ScopePart => ref _ui.Scopes.Of(ref Desc.Scope, ref Desc.Parts);
    private ref ControlDesc ControlPart => ref _ui.Controls.Of(ref Desc.Control, ref Desc.Parts);
    private ref SemanticsDesc SemanticsPart => ref _ui.Semantics.Of(ref Desc.Semantics, ref Desc.Parts);
    private ref FocusDesc FocusPart => ref _ui.Focuses.Of(ref Desc.Focus, ref Desc.Parts);
    private ref OverlayDesc OverlayPart => ref _ui.Overlays.Of(ref Desc.Overlay, ref Desc.Parts);
    private ref TooltipDesc TooltipPart => ref _ui.Tooltips.Of(ref Desc.Tooltip, ref Desc.Parts);
    private ref FieldDesc FieldPart => ref _ui.Fields.Of(ref Desc.Field, ref Desc.Parts);
    private ref SpanDesc SpanPart => ref _ui.Spans.Of(ref Desc.Span, ref Desc.Parts);
    private ref PictureDesc PicturePart => ref _ui.Pictures.Of(ref Desc.Picture, ref Desc.Parts);
    private ref MotionDesc MotionPart => ref _ui.Motions.Of(ref Desc.Motion, ref Desc.Parts);
    private ref DragDesc DragPart => ref _ui.Drags.Of(ref Desc.Drag, ref Desc.Parts);
    private ref StickyDesc StickyPart => ref _ui.Stickies.Of(ref Desc.Sticky, ref Desc.Parts);
    private ref GridDesc GridPart => ref _ui.Grids.Of(ref Desc.Grid, ref Desc.Parts);

    internal int Index { get; }
    internal Ui<TMsg> Owner => _ui;

    /// <summary>
    /// Which one this element is among its siblings, kept from render to render: a list row's item, or a name to
    /// find it by (<c>Focus</c>, <c>LabelledBy</c>). Ids are per parent, so <c>Id(1)</c> in each row doesn't clash.
    /// Without one, an element is known by the line that made it, and among elements from that line (a loop) by
    /// which one it is, so one shown or hidden above it doesn't move it. On a control that hands back its body to fill
    /// (<c>Expander</c>, <c>Table</c>), it names the whole control. A number, a string or a <see cref="Guid"/>: the
    /// same id every call that finds an element takes (<c>Focus</c>, <c>ScrollIntoView</c>, <c>LabelledBy</c>).
    /// </summary>
    public Element<TMsg> Id(ElementId id) => SetId(id.Value);

    internal Element<TMsg> SetId(long key)
    {
        int to = _ui.Scopes[Desc.Scope].KeyTo;
        ref ElementDesc<TMsg> desc = ref to != 0 ? ref _ui.Items[to - 1] : ref Desc;
        desc.Key = key;
        desc.HasKey = true;
        return this;
    }

    /// <summary>Whether it has a name of its own: <c>Label</c>, not a field's placeholder.</summary>
    public bool HasLabel =>
        _ui.Semantics[Desc.Semantics] is { LabelIsFallback: false } semantics
        && (semantics.Label != null || semantics.LabelLength != 0);

    /// <summary>Whether it has been given a <c>Description</c>.</summary>
    public bool HasDescription => _ui.Semantics[Desc.Semantics].Description != null;

    /// <summary>What <see cref="Tag"/> put on this element, or null.</summary>
    public object? TagObject => _ui.Controls[Desc.Control].State;

    /// <summary>Whether it has been given an <c>Id</c>.</summary>
    public bool HasId => Desc.HasKey;

    /// <summary>Whether it has been given a role, or is an element that has one.</summary>
    public bool HasRole => _ui.Semantics[Desc.Semantics].Role != CushtyUI.Role.None;

    /// <summary>Whether it is a text.</summary>
    public bool HasText => Desc.HasText;

    /// <summary>Whether it has padding on any side.</summary>
    public bool HasPadding => Desc.Layout.Padding != default;

    /// <summary>
    /// Whether it takes its place among what else is in its parent: not a popup, a dialog or one placed by
    /// <c>Absolute</c>, which go over them.
    /// </summary>
    public bool IsInFlow => !_ui.Overlays[Desc.Overlay].Shown && !Desc.Layout.Absolute;
}
