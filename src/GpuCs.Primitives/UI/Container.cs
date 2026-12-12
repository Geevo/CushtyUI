namespace GpuCs.UI;

/// <summary>
/// A container being described this render (<c>Row()</c>, <c>Column()</c>, <c>Card()</c>), open as it's made: what
/// follows goes in it until the <c>using</c> round it ends, <c>using (Row().Gap(8)) { ... }</c>. Only a container
/// goes in a <c>using</c>; a leaf (a <c>Text</c>, a <c>Button</c>) is an <see cref="Element{TMsg}"/>, which doesn't
/// open, so a <c>using</c> round one doesn't compile. It takes every setting an element does and is one where an
/// element is asked for.
/// </summary>
public readonly partial struct Container<TMsg> : IDisposable where TMsg : struct
{
    private readonly Element<TMsg> _element;

    internal Container(Element<TMsg> element) => _element = element;

    /// <summary>The container as an element, where one is asked for.</summary>
    public static implicit operator Element<TMsg>(Container<TMsg> container) => container._element;

    /// <summary>Closes this container, opened as it was made: the end of the <c>using</c> round it.</summary>
    public void Dispose() => _element.Owner.Close(_element.Index);

    /// <summary>
    /// Whether this container, open as it was made, is narrower than <paramref name="width"/> logical px, for a part
    /// of a page that lays out by the room it's given rather than the window's (a container query):
    /// <code>
    /// using (Container&lt;Msg&gt; detail = Card(id: "detail").Grow())
    /// {
    ///     bool stacked = detail.Below(480);
    ///     using (Row().Gap(12).Direction(stacked ? Axis.Column : Axis.Row)) { ... }
    /// }
    /// </code>
    /// The answer is from the width it was last laid out at (before its first layout, the window's); where the layout
    /// that follows crosses the width, the window is described again before it's shown. Ask inside its <c>using</c>,
    /// once its key is set, up to four widths an element. The headless script's <c>sweep</c> finds the window widths
    /// where an answer changes and checks the page each side of them.
    /// </summary>
    public bool Below(float width) => _element.Owner.ElementBelow(_element.Index, width);

    /// <summary>
    /// <paramref name="narrow"/> when this container is narrower than <paramref name="at"/> (<see cref="Below"/>),
    /// else <paramref name="wide"/>.
    /// </summary>
    public T ByWidth<T>(float at, T narrow, T wide) => Below(at) ? narrow : wide;

    /// <summary>
    /// Three sizes of this container: <paramref name="narrow"/> under <paramref name="at"/>,
    /// <paramref name="medium"/> under <paramref name="at2"/>, else <paramref name="wide"/>.
    /// </summary>
    public T ByWidth<T>(float at, T narrow, float at2, T medium, T wide)
    {
        if (Below(at))
        {
            return narrow;
        }

        return Below(at2) ? medium : wide;
    }

    /// <summary>
    /// For a <see cref="Virtualize(int, float)"/> list open as it was made: the rows on screen, to describe from
    /// <c>First</c> to <c>End - 1</c>, which a <c>foreach</c> walks. Ask inside its <c>using</c>, once its settings
    /// are chained:
    /// <code>
    /// using (Container&lt;Msg&gt; list = Column(label: "People").FillWidth().Virtualize(count, 32))
    /// {
    ///     foreach (int person in list.RowsOnScreen)
    ///     {
    ///         PersonRow(person);
    ///     }
    /// }
    /// </code>
    /// </summary>
    public VirtualWindow RowsOnScreen => _element.Owner.RowsOnScreen(_element.Index);

    /// <summary>
    /// For a column of many rows in a scrolling page, among other content: the rows near what the scroller shows, to
    /// describe from <c>First</c> to <c>End - 1</c>, each one element, in order; the rest stand as space as tall as
    /// they were laid out. <paramref name="keys"/> say which row is which, one a row (an id's hash, say), so a row's
    /// height stays with it when rows are added, removed or moved. Ask inside its <c>using</c>, before anything else
    /// goes in it:
    /// <code>
    /// using (Container models = Column(label: "Models").Gap(4))
    /// {
    ///     foreach (int model in models.RowsNearView(_modelKeys))
    ///     {
    ///         ModelRow(_models[model]);
    ///     }
    /// }
    /// </code>
    /// A page that is one list scrolls it as a <c>Virtualize</c> list instead.
    /// </summary>
    public VirtualWindow RowsNearView(ReadOnlySpan<long> keys) => _element.Owner.RowsNearView(_element.Index, keys);

    /// <inheritdoc cref="Element{TMsg}.ControlObject"/>
    public object? ControlObject => _element.ControlObject;

    /// <inheritdoc cref="Element{TMsg}.IsVirtualPast(int)"/>
    public bool IsVirtualPast(int count) => _element.IsVirtualPast(count);
}
