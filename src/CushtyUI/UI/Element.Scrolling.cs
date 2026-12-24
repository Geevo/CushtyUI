namespace CushtyUI;

// Scrolling: a scroll container, its scrollbars, a virtual list's rows, and what stays put as it scrolls.
public readonly partial struct Element<TMsg> where TMsg : struct
{
    /// <summary>
    /// Scrolled into view when it first appears in a window already shown: a message about a field, put under it.
    /// </summary>
    public Element<TMsg> RevealOnAppear()
    {
        FocusPart.RevealOnAppear = true;
        return this;
    }

    /// <summary>
    /// Whether this element is virtualised and its visible window extends past <paramref name="count"/>.
    /// </summary>
    public bool IsVirtualPast(int count)
    {
        ref ElementDesc<TMsg> desc = ref Desc;
        ref readonly ListDesc list = ref _ui.Lists[desc.List];
        return list.Virtual && list.End > count;
    }

    /// <summary>
    /// What's in this element goes sideways with the scroller beside it, in what they're both in, as a table's titles
    /// with its rows.
    /// </summary>
    public Element<TMsg> FollowSideways(bool follow = true)
    {
        Desc.Layout.FollowsSideways = follow;
        return this;
    }

    /// <summary>
    /// The first <paramref name="start"/> of this row's children and the last <paramref name="end"/> stay put as the
    /// list it's a row of scrolls sideways, or the scroller that moves what it's in (<see cref="FollowSideways"/>), and
    /// the others go under them: a spreadsheet's frozen columns.
    /// </summary>
    public Element<TMsg> PinCells(int start, int end = 0)
    {
        Desc.Layout.PinnedAtStart = (byte)Math.Clamp(start, 0, byte.MaxValue);
        Desc.Layout.PinnedAtEnd = (byte)Math.Clamp(end, 0, byte.MaxValue);
        return this;
    }

    /// <summary>
    /// Makes this a scroll container. Wheel/trackpad scrolling runs on the render thread (the app is
    /// not called per scroll frame); content along the scroll axes doesn't size the element, so give
    /// it a fixed size or let it grow.
    /// </summary>
    public Element<TMsg> Scroll(ScrollMode mode = ScrollMode.Vertical)
    {
        Desc.Layout.Scroll = mode;
        Desc.Layout.Clip = mode != ScrollMode.None || Desc.Layout.Clip;
        return this;
    }

    /// <summary>
    /// Says the app scrolls this box's content itself along <paramref name="axes"/>, as a reader moving its rows by
    /// line with its own OnWheel and OnKey: the box clips, check doesn't call what runs past it along them cut off, and
    /// nothing scrolls it natively, so a key its OnKey leaves isn't scrolled by a scroll area of its own.
    /// </summary>
    public Element<TMsg> ScrollsItself(ScrollMode axes = ScrollMode.Vertical)
    {
        Desc.Layout.ScrollsItself = axes;
        Desc.Layout.Clip = axes != ScrollMode.None || Desc.Layout.Clip;
        return this;
    }

    /// <summary>
    /// Shows overlay scrollbars on the axes whose content overflows. The compositor draws the thumb
    /// from the presented offset every frame; dragging it, or clicking the track to page, needs no re-render.
    /// The bars lie over the content; with <paramref name="gutter"/> the content keeps out from under them (code, a
    /// document), with a strip as wide as a bar, widened on hover (<see cref="Theme.ScrollbarHoverThickness"/>), and
    /// the gap either side of it added to the padding on the bars' sides.
    /// </summary>
    public Element<TMsg> Scrollbars(float thickness = 6, bool gutter = false)
    {
        Desc.Layout.Scrollbar = MathF.Max(0, thickness);
        Desc.Layout.ScrollbarGutter = gutter;
        return this;
    }

    /// <summary>
    /// Makes this a vertically scrolling list of <paramref name="count"/> rows, each
    /// <paramref name="rowHeight"/> tall (plus <c>Gap</c>). Only rows near the visible range are
    /// described: in its <c>using</c>, take <c>RowsOnScreen</c> first and describe rows <c>First</c> to <c>End - 1</c>,
    /// in order, keyed by index. Scrolling stays on the render thread; the app re-renders only when the
    /// realised window moves by a page.
    /// </summary>
    /// <example>
    /// <code>
    /// using (Element&lt;Msg&gt; list = ui.Column().Grow().Virtualize(items.Length, 40))
    /// {
    ///     VirtualWindow rows = list.RowsOnScreen;
    ///     for (int i = rows.First; i &lt; rows.End; i++)
    ///         ui.Text(items[i]).Id(i);
    /// }
    /// </code>
    /// </example>
    public Element<TMsg> Virtualize(int count, float rowHeight) => Virtualize(count, rowHeight, count);

    /// <summary>
    /// As <see cref="Virtualize(int, float)"/>, reserving trailing rows past <paramref name="dataCount"/> for the
    /// container itself (such as a loading row added on close) while capping the caller's window to
    /// <paramref name="dataCount"/>.
    /// </summary>
    public Element<TMsg> Virtualize(int count, float rowHeight, int dataCount)
    {
        ref ElementDesc<TMsg> desc = ref Desc;
        int total = Math.Max(0, count);
        ref ListDesc list = ref _ui.Lists.Of(ref desc.List, ref desc.Parts);
        list.Virtual = true;
        list.Count = total;
        list.DataCount = Math.Clamp(dataCount, 0, total);
        list.RowHeight = MathF.Max(1, rowHeight);
        desc.Layout.Scroll = ScrollMode.Vertical;
        desc.Layout.Clip = true;
        desc.Layout.Direction = Axis.Column;
        return this;
    }

    /// <summary>
    /// Makes this a vertically scrolling list of <paramref name="rows"/>, each as tall as it lays out: chat messages, a
    /// feed. In its <c>using</c>, take <c>RowsOnScreen</c> first and describe rows <c>First</c> to <c>End - 1</c>, in
    /// order, each keyed by the app's id for it. Rows taller than they were estimated, or inserted above the view,
    /// leave what is in view where it is. <paramref name="edges"/> comes when <see cref="ListRows.AtEnd"/>, <see
    /// cref="ListRows.NearStart"/> or <see cref="ListRows.NearEnd"/> changes: show "jump to latest", load older rows
    /// or more. Add <c>StickToEnd()</c> for a list
    /// that starts at its end and follows rows added there.
    /// </summary>
    /// <example>
    /// <code>
    /// using (Element&lt;Msg&gt; list = ui.Column().Grow().Gap(4).Virtualize(_rows, new Msg(Act.Edges)).StickToEnd())
    /// {
    ///     VirtualWindow rows = list.RowsOnScreen;
    ///     for (int i = rows.First; i &lt; rows.End; i++)
    ///         Message(ui, _messages[i]).Id(_messages[i].Id);
    /// }
    /// </code>
    /// </example>
    public Element<TMsg> Virtualize(ListRows rows, TMsg edges)
    {
        ArgumentNullException.ThrowIfNull(rows);
        Virtualize(rows.Count, rows.Estimate);
        ControlPart.State = rows;
        HandlersPart.Change = edges;
        return this;
    }

    /// <summary>
    /// As <see cref="Virtualize(ListRows, TMsg)"/>, and <paramref name="moved"/> comes when the row at the top of the
    /// view (<see cref="ListRows.TopRow"/>) changes as it scrolls: a reader's "Line 1,234 of 5,196", a hex viewer's
    /// offset. <see cref="ListRows.ShowAtTop"/> puts a row there from a command.
    /// </summary>
    public Element<TMsg> Virtualize(ListRows rows, TMsg edges, TMsg moved)
    {
        Virtualize(rows, edges);
        ref HandlerDesc<TMsg> handlers = ref HandlersPart;
        handlers.Moved = moved;
        handlers.HasMoved = true;
        return this;
    }

    /// <summary>
    /// Scrolled to its end, this scroll container stays there as its content grows, scrolling on to each new end: a
    /// chat, a log, a terminal. Scrolled up to read, it stays where it is. A <see cref="Virtualize(ListRows, TMsg)"/>
    /// list also starts at its end.
    /// </summary>
    public Element<TMsg> StickToEnd(bool on = true)
    {
        Desc.Layout.StickToEnd = on;
        return this;
    }

    /// <summary>
    /// Holds this element at the top of the scroll container it's in as the content scrolls under it, until the end
    /// of its parent pushes it on: a group's header in a long list, a page's title. Drawn over what scrolls under it.
    /// A direct child of the scroller stays for good. Held with what's inside it, a search row with its field.
    /// <paramref name="top"/> holds it that far below the top, under another held element: a project's header under
    /// a search row 40 px tall takes <c>.Sticky(top: 40)</c>.
    /// </summary>
    public Element<TMsg> Sticky(bool on = true, float top = 0)
    {
        StickyPart.On = on;
        StickyPart.Top = top;
        return this;
    }

    /// <summary>
    /// For a <see cref="Virtualize"/> list: rows that start a group (a month, a letter) get
    /// <paramref name="headerHeight"/> more room above them for a heading. <paramref name="rows"/> holds their indices
    /// in ascending order, the first <paramref name="count"/> of it; the list keeps a copy. Each of those rows is
    /// arranged <c>rowHeight + headerHeight</c> tall: describe the heading at its top and the row under it. Finding a
    /// row's place costs a binary search, so a long list with many groups scrolls as a plain one does.
    /// </summary>
    public Element<TMsg> VirtualHeaders(int[] rows, int count, float headerHeight)
    {
        ref ElementDesc<TMsg> desc = ref Desc;
        ref ListDesc list = ref _ui.Lists.Of(ref desc.List, ref desc.Parts);
        list.HeaderRows = rows;
        list.HeaderCount = Math.Clamp(count, 0, rows.Length);
        list.HeaderHeight = MathF.Max(0, headerHeight);
        return this;
    }
}
