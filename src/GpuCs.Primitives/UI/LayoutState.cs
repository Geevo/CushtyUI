using System.Numerics;

namespace GpuCs.UI;

/// <summary>
/// A layout of the app's own for what an element holds, given to it with <c>Layout(state)</c>: subclass it and put each
/// child where it goes in <see cref="OnLayout"/>, as a split puts its panes either side of its divider. The element
/// itself is measured as any row or column is. Children taken out of the flow (<c>Absolute</c>, <c>Pin</c>, popups)
/// aren't counted.
/// </summary>
public abstract class LayoutState
{
    private RectF[] _rects = new RectF[4];
    private Vector2[] _sizes = new Vector2[4];

    /// <summary>The room inside the element's padding.</summary>
    protected Vector2 Room { get; private set; }

    /// <summary>The axis the element was given with <c>Direction</c>.</summary>
    protected Axis Direction { get; private set; }

    /// <summary>How many children there are to place.</summary>
    protected int Count { get; private set; }

    /// <summary>The size the child <paramref name="child"/> takes of itself.</summary>
    protected Vector2 SizeOf(int child) => _sizes[child];

    /// <summary>
    /// Puts the child <paramref name="child"/> at (<paramref name="x"/>, <paramref name="y"/>) in the room, as big as
    /// given. One that isn't placed has no size.
    /// </summary>
    protected void Place(int child, float x, float y, float width, float height) =>
        _rects[child] = new RectF(x, y, width, height);

    /// <summary>Places the children. Runs whenever the room, what's in it or this state has changed.</summary>
    protected abstract void OnLayout();

    /// <summary>
    /// What the children it was given lack, as <c>check</c> says it at the element's line: "a second pane, beside the
    /// first". Null when there is nothing amiss.
    /// </summary>
    protected virtual string? Lacks => null;

    /// <summary>What places the children changed: the next render lays them out again.</summary>
    protected void Changed() => Version++;

    internal int Version { get; private set; }

    internal void Begin(Vector2 room, Axis direction)
    {
        Room = room;
        Direction = direction;
        Count = 0;
    }

    internal void Add(Vector2 size)
    {
        if (Count == _sizes.Length)
        {
            Array.Resize(ref _sizes, Count * 2);
            Array.Resize(ref _rects, Count * 2);
        }

        _sizes[Count] = size;
        _rects[Count++] = default;
    }

    internal void Run() => OnLayout();

    internal string? Lacking => Count == 0 ? null : Lacks;

    internal RectF RectOf(int child) => _rects[child];
}

/// <summary>
/// A value a screen reader reads as it is when asked, rather than as it was at the last render: where a layout or a
/// drag put something. Give it to its element with <c>Value(source)</c>.
/// </summary>
public interface IValueSource
{
    /// <summary>The value now.</summary>
    double Value { get; }

    /// <summary>The least it can be.</summary>
    double Minimum { get; }

    /// <summary>The most it can be.</summary>
    double Maximum { get; }

    /// <summary>How far one step moves it.</summary>
    double Step { get; }

    /// <summary>The value as words, read in place of the number: a date. Null for the number itself.</summary>
    string? ValueText => null;
}
