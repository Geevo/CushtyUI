using System.Numerics;

namespace CushtyUI;

/// <summary>Which way a drag source moves: anywhere, or held to a line (<c>Draggable(payload, axis)</c>).</summary>
public enum DragAxis
{
    /// <summary>Anywhere in the window.</summary>
    Both,
    /// <summary>Left and right only, inside the source's parent: tabs along a strip.</summary>
    Horizontal,
    /// <summary>Up and down only, inside the source's parent: rows in a list.</summary>
    Vertical,
}

/// <summary>
/// The drag in progress, if any: an element made <c>Draggable</c> being moved inside the app, or files or text
/// being dragged in from another app. Read it in <c>Render</c> (to draw a preview, a target's highlight or
/// an insertion line) and in <c>Update</c> while a drop message is handled. The host fills it in; one instance
/// is reused, so reading it allocates nothing.
/// </summary>
public sealed class DragState
{
    /// <summary>The way the source moves: <c>Draggable(payload, axis)</c>.</summary>
    public DragAxis Axis { get; internal set; }

    /// <summary>A drag is in progress (or its drop is being handled).</summary>
    public bool Active { get; internal set; }

    /// <summary>Dragged in from another app (files or text) rather than from an element in this window.</summary>
    public bool External { get; internal set; }

    /// <summary>The source's <c>Draggable</c> payload (in-app drags).</summary>
    public long Payload { get; internal set; }

    /// <summary>
    /// The pointer, in window logical px. For a source made <c>Draggable(payload, axis)</c>, the pointer held on
    /// that axis through the press and inside the source's parent.
    /// </summary>
    public Vector2 Point { get; internal set; }

    /// <summary>
    /// Where in the source the pointer pressed (from its top-left corner): a preview drawn at <c>Point - Grab</c> stays
    /// under the same spot.
    /// </summary>
    public Vector2 Grab { get; internal set; }

    /// <summary>The source's size as presented when the drag started.</summary>
    public Vector2 SourceSize { get; internal set; }

    /// <summary>A drop target (<c>OnDrop</c>, or <c>OnFileDrop</c> for external drags) is under the pointer.</summary>
    public bool OverTarget { get; internal set; }

    /// <summary>The pointer relative to the target's top-left corner as presented (scrolling included).</summary>
    public Vector2 TargetPoint { get; internal set; }

    /// <summary>The target's presented size.</summary>
    public Vector2 TargetSize { get; internal set; }

    /// <summary>
    /// Where the dragged item would land among the target's <c>Draggable</c> children, for reordering: 0 before
    /// the first, their count after the last. The slot whose place is nearest the dragged item's leading edge,
    /// along the target's direction, with the children laid out as if the <c>DropGap</c> weren't there, so the
    /// gap moving doesn't move the slot. The dragged item itself is best left out of the target while it is
    /// dragged. -1 when not over a target. A target that wraps is read as one line.
    /// </summary>
    public int Slot { get; internal set; } = -1;

    /// <summary>
    /// Where in the text field under the pointer the drop lands, as an index into its text, its wrapping and scrolling
    /// counted: what's dropped on a field goes in there rather than at its caret. -1 when the pointer isn't over a
    /// text field that is, or is inside, the drop target.
    /// </summary>
    public int TextIndex { get; internal set; } = -1;

    /// <summary>True while <c>Update</c> handles the drop message; the other properties describe the drop.</summary>
    public bool Dropped { get; internal set; }

    /// <summary>Files dropped from another app (paths), while their drop message is handled.</summary>
    public IReadOnlyList<string> Files => FileList;

    /// <summary>Text dropped from another app, while its drop message is handled (null if none).</summary>
    public string? Text { get; internal set; }

    /// <summary>
    /// The pointer is in the upper half of the target, or of the row it's over in a list that takes the drop itself
    /// (<see cref="RowsState.DropRow"/>): an item dropped there goes before it.
    /// </summary>
    public bool InUpperHalf { get; internal set; }

    internal List<string> FileList { get; } = [];

    internal void Clear()
    {
        Active = External = OverTarget = Dropped = InUpperHalf = false;
        Payload = 0;
        Axis = DragAxis.Both;
        Point = Grab = SourceSize = TargetPoint = TargetSize = default;
        Slot = TextIndex = -1;
        Text = null;
        if (FileList.Count > 0)
        {
            FileList.Clear();
        }
    }

    /// <summary>What is dragged and where it is, for a message or a debugger.</summary>
    public override string ToString()
    {
        if (!Active)
        {
            return "no drag";
        }

        string source = External ? "external" : $"payload {Payload}";
        string target = OverTarget
            ? $" over target at {TargetPoint.X:0.#},{TargetPoint.Y:0.#} of {TargetSize.X:0.#}x{TargetSize.Y:0.#}"
            : "";
        string dropped = Dropped ? " dropped" : "";
        return $"{source} at {Point.X:0.#},{Point.Y:0.#}{target}{dropped}";
    }
}
