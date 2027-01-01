using System.Runtime.CompilerServices;
using CushtyUI.Imaging;
using CushtyUI.Platform;

namespace CushtyUI;

public static partial class UiComponents
{
    /// <summary>
    /// A row of <see cref="TabCore{TMsg}(Ui{TMsg}, bool, TMsg, ReadOnlySpan{char}, VectorPath, int, string, int,
    /// string)">Tab</see>s with an underline that slides to the selected one. It is one Tab stop: Tab lands on the
    /// selected tab; Left and Right move and select, Home and End jump to the ends, and Ctrl+Tab and Ctrl+Shift+Tab
    /// cycle from anywhere in the window. When the tabs don't fit, the row scrolls sideways (wheel or drag of the
    /// trackpad) and keeps the selected tab in view. Put the selected tab's content in a <see cref="TabPanel{TMsg}"/>
    /// below it. Use <c>using (Tabs(label: "Sections")) { Tab(...); ... }</c>.
    /// </summary>
    private static Element<TMsg> TabsCore<TMsg>(
        Ui<TMsg> ui,
        TabLook look = TabLook.Underline,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        bool inRow = ui.Parent.Direction == Axis.Row;
        bool sidebar = look is TabLook.Sidebar or TabLook.Rail;
        Element<TMsg> list = sidebar
            ? ui.Column(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember).Gap(2)
            : ui.Row(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
                .Gap(2)
                .Scroll(ScrollMode.Horizontal);
        if (!sidebar && inRow)
        {
            // Shrink acts along the parent's main axis. In a row it lets the strip start at its content width.
            list.Shrink();
        }

        bool droplet = look == TabLook.Droplet;
        list.Role(Role.TabList).RovingFocus(Roving.Tabs).TabList(look);
        if (droplet)
        {
            // The list clips what scrolls, and the droplet's spring and stretch carry it past the first and last tab.
            list.PadX(Ui<TMsg>.DropletRoom);
        }

        if (!sidebar)
        {
            Theme theme = ui.Theme;
            Element<TMsg> indicator = droplet
                ? ui.SelectionDroplet(999)
                : ui.Box().Absolute(0, 0).Size(0, 2).Radius(1).Fill(theme.Accent).Animate(theme.Spring)
                    .Role(Role.Decoration);
            indicator.Id("cushtyui.tabs.indicator").SelectionIndicator();
        }

        return list;
    }

    /// <summary>
    /// One tab of <see cref="Tabs{TMsg}"/> with an optional icon beside its label, and <paramref name="count"/> after
    /// it when there is one (unread mail, open tasks). Clicking it, or moving to it with the arrow keys, delivers
    /// <paramref name="select"/>.
    /// </summary>
    private static Element<TMsg> TabCore<TMsg>(
        Ui<TMsg> ui,
        bool selected,
        TMsg select,
        ReadOnlySpan<char> label,
        VectorPath? icon = null,
        int count = 0,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        Theme theme = ui.Theme;
        OpenContainer parent = ui.Parent;
        bool inTabs = parent.Roving == Roving.Tabs;
        if (inTabs && parent.TabLook is TabLook.Sidebar or TabLook.Rail)
        {
            bool rail = parent.TabLook == TabLook.Rail && icon != null;
            return SidebarTab(ui, selected, select, label, icon, count, rail, callerFile, callerLine, callerMember);
        }

        bool droplet = parent.TabLook == TabLook.Droplet;
        ColorF foreground = selected ? theme.Text : theme.MutedText;
        Element<TMsg> tab = ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .PadX(droplet ? 16 : 12).PadY(8)
            .Radius(droplet ? 999 : theme.Radius)
            .HoverFill(theme.Hover)
            .OnClick(select)
            .Role(Role.Tab, selected);
        if (icon != null || count > 0)
        {
            tab.Direction(Axis.Row).Gap(6).AlignItems(Align.Center);
        }

        using (ui.Open(tab))
        {
            if (icon != null)
            {
                ui.Icon(icon, id: 1, role: Role.Decoration).Size(16, 16).TextColor(foreground).Animate(theme.Spring);
            }

            ui.Text(label, id: 2).TextColor(foreground).Ellipsis().Animate(theme.Spring);
            if (count > 0)
            {
                ui.Text($"{count:N0}", id: 3, role: Role.Decoration)
                    .FontSize(theme.CaptionSize).TextColor(theme.MutedText);
            }
        }

        return tab;
    }

    /// <summary>
    /// A document's tab in <see cref="Tabs{TMsg}"/>, as an editor's: its label, and after it a button that sends
    /// <paramref name="close"/>, shown on the selected tab and on any the pointer is over (and to a screen reader or
    /// the keyboard always, named "Close" and the label). A middle click on the tab closes it too, and Delete while it
    /// has the focus. While <paramref name="unsaved"/> a dot stands where the button is, turning into it under the
    /// pointer. Clicking the tab sends <paramref name="select"/>. To let the tabs be dragged into another order, make
    /// each <c>.Draggable(id, DragAxis.Horizontal)</c> and the strip <c>.OnDrop(MoveCommand)</c>, which reads
    /// <see cref="DragState.Slot"/>.
    /// </summary>
    private static Element<TMsg> TabCore<TMsg>(
        Ui<TMsg> ui,
        bool selected,
        TMsg select,
        TMsg close,
        ReadOnlySpan<char> label,
        bool unsaved = false,
        VectorPath? icon = null,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        // The close button's box and the cross in it, and the unsaved dot in its place.
        const float CloseSize = 20;
        const float CrossSize = 14;
        const float DotSize = 8;

        Theme theme = ui.Theme;
        ColorF foreground = selected ? theme.Text : theme.MutedText;
        Element<TMsg> tab = ui.Row(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .PadStart(12).PadEnd(6).PadY(8).Gap(6).AlignItems(Align.Center)
            .Radius(theme.Radius)
            .HoverFill(theme.Hover)
            .OnClick(select)
            .OnMiddleClick(close)
            .OnKey(Keys.Delete, close)
            .Role(Role.Tab, selected);
        if (unsaved)
        {
            tab.Description("unsaved");
        }

        using (ui.Open(tab))
        {
            if (icon != null)
            {
                ui.Icon(icon, id: 1, role: Role.Decoration).Size(16, 16).TextColor(foreground).Animate(theme.Spring);
            }

            ui.Text(label, id: 2).TextColor(foreground).Ellipsis().Animate(theme.Spring);
            using (ui.Open(ui.Box(id: 3).Size(CloseSize, CloseSize)))
            {
                if (unsaved)
                {
                    ui.Box(id: 1, role: Role.Decoration)
                        .Absolute((CloseSize - DotSize) / 2, (CloseSize - DotSize) / 2)
                        .Size(DotSize, DotSize)
                        .Radius(DotSize / 2)
                        .Fill(foreground)
                        .HitTest(false)
                        .HideOnHover();
                }

                Element<TMsg> button = ui.Box(id: 2)
                    .Size(CloseSize, CloseSize)
                    .AlignItems(Align.Center).Justify(Justify.Center)
                    .Radius(MathF.Max(0, theme.Radius - 2))
                    .HoverFill(theme.Hover)
                    .OnClick(close)
                    .Role(Role.Button);
                button.Label(CushtyWords.CloseTab(label));
                if (!selected || unsaved)
                {
                    button.ShowOnHover();
                }

                using (ui.Open(button))
                {
                    ui.Icon(Icons.Close, id: 1, role: Role.Decoration).Size(CrossSize, CrossSize).TextColor(foreground);
                }
            }
        }

        return tab;
    }

    // A tab of a sidebar (Tabs(TabLook.Sidebar)): a row with its icon, filled with a tint of the accent when selected,
    // its count at the end; on a rail, its icon alone.
    private static Element<TMsg> SidebarTab<TMsg>(
        Ui<TMsg> ui,
        bool selected,
        TMsg select,
        ReadOnlySpan<char> label,
        VectorPath? icon,
        int count,
        bool rail,
        string callerFile,
        int callerLine,
        string callerMember) where TMsg : struct
    {
        // How much accent the selected tab's tint takes, more on a dark page, where a tint shows less.
        const float TintLight = 0.12f;
        const float TintDark = 0.20f;
        const float IconSize = 18;

        Theme theme = ui.Theme;
        ColorF fill = selected ? theme.Accent.WithAlpha(theme.IsDark ? TintDark : TintLight) : ColorF.Transparent;
        // Between body text and small: a sidebar's labels are read often but sit beside the page's own text.
        float fontSize = (theme.SmallSize + theme.FontSize) / 2;
        Element<TMsg> tab = ui.Row(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .PadX(10).PadY(8).Gap(11).AlignItems(Align.Center)
            .Fill(fill).HoverFill(selected ? fill : theme.Hover).PressedFill(theme.Pressed).Radius(theme.Radius)
            .OnClick(select)
            .Role(Role.Tab, selected);
        using (ui.Open(tab))
        {
            if (icon != null)
            {
                ui.Icon(icon, id: 1, role: Role.Decoration)
                    .Size(IconSize)
                    .TextColor(selected ? theme.AccentText : theme.MutedText);
            }

            if (rail)
            {
                tab.Label(label);
                return tab;
            }

            // A label too long for the sidebar ends in "…" rather than running out under its edge.
            ui.Text(label, id: 2)
                .Grow()
                .FontSize(fontSize).TextColor(theme.Text).Bold(selected).Ellipsis();
            if (count > 0)
            {
                ui.Text($"{count:N0}", id: 3, role: Role.Decoration)
                    .FontSize(theme.CaptionSize).TextColor(theme.Readable(theme.MutedText, fill)).Bold(selected);
            }
        }

        return tab;
    }

    /// <summary>
    /// A segmented control: a row of <see cref="SegmentCore{TMsg}">Segment</see>s on a track, with a raised pill behind
    /// the selected one that slides and stretches to it. For picking one of a few views or modes. It is one Tab stop:
    /// Left and Right move and select, Home and End jump to the ends. Read as a radio group; name it with <c>Label</c>.
    /// In a control wider than its segments they grow to fill it: <c>Share()</c> on each makes them equal, and
    /// <c>SelfStart()</c> on the control keeps it as narrow as they are in a column.
    /// Use <c>using (ui.Segmented().Label("View")) { ui.Segment(...); ... }</c>.
    /// </summary>
    private static Element<TMsg> SegmentedCore<TMsg>(
        Ui<TMsg> ui,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        Theme theme = ui.Theme;
        // On glass the track is a shade over what shows through, so the droplet has something to bend.
        bool glass = ui.IsOnGlass() && !ui.ReducedTransparency;
        ColorF track = glass ? theme.Pressed : ColorF.Over(theme.Background, theme.Pressed);
        return ui.Row(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Gap(2)
            .Pad(2)
            .Radius(theme.Radius + 2)
            .Fill(track)
            .Role(Role.RadioGroup)
            .RovingFocus(Roving.Segments);
    }

    /// <summary>
    /// One segment of <see cref="Segmented{TMsg}"/>: its label, in the text colour when <paramref name="selected"/>
    /// and muted otherwise. Clicking it, or moving to it with the arrow keys, delivers <paramref name="select"/>.
    /// </summary>
    private static Element<TMsg> SegmentCore<TMsg>(
        Ui<TMsg> ui,
        bool selected,
        TMsg select,
        ReadOnlySpan<char> label,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        Theme theme = ui.Theme;
        // The pill is the track's first child, added with its first segment, like the tab underline.
        OpenContainer parent = ui.Parent;
        bool glass = ui.IsOnGlass() && !ui.ReducedTransparency;
        bool first = parent.Roving == Roving.Segments && parent.ChildCount == 0;
        if (first && glass)
        {
            ui.SelectionDroplet(theme.Radius).SelectionIndicator();
        }
        else if (first)
        {
            ColorF neutralPill = theme.IsDark ? theme.Track : theme.RaisedSurface;
            ColorF pillFill = parent.AccentPill ? theme.AccentFill : neutralPill;
            Element<TMsg> pill = ui.Box().Absolute(0, 0).Radius(theme.Radius)
                .Fill(pillFill).Animate(theme.Spring).Role(Role.Decoration);
            if (!parent.AccentPill && theme.KnobShadow.A > 0)
            {
                pill.Shadow(0, 1, 2.5f, theme.KnobShadow);
            }

            pill.SelectionIndicator();
        }

        Element<TMsg> segment = ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .PadX(12).PadY(5)
            .Grow()
            .Radius(theme.Radius)
            .HoverFill(theme.Hover)
            .OnClick(select)
            .AlignItems(Align.Center)
            .Role(Role.RadioButton, selected);
        // On glass the droplet shows which is selected, and muted text over the shaded track fell under 4.5:1.
        ColorF selectedText = parent.AccentPill && !glass ? theme.OnAccent : theme.Text;
        ColorF unselectedText = glass ? theme.Text : theme.MutedText;
        ColorF labelColor = selected ? selectedText : unselectedText;
        using (ui.Open(segment))
        {
            ui.Text(label).TextColor(labelColor).Animate(theme.Spring);
        }

        return segment;
    }

    extension<TMsg>(Ui<TMsg>) where TMsg : struct
    {
        /// <summary>Diameter of a slider's knob (logical px).</summary>
        public static float SliderKnob => SliderState.KnobSize;
    }

    /// <summary>
    /// A horizontal slider over <paramref name="state"/> (app state: the same instance every render).
    /// Dragging, clicking the track, or the arrow, Page and Home/End keys while focused set
    /// <see cref="SliderState.Value"/> and deliver <paramref name="changed"/>, at most once per presented frame, and
    /// once more as the pointer lets go: <c>if (!_volume.Held) { Save(); }</c> there saves once a drag, not each step.
    /// Give it a width (or <c>Grow</c>).
    /// </summary>
    private static Element<TMsg> SliderCore<TMsg>(
        Ui<TMsg> ui,
        SliderState state,
        TMsg changed,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        Theme theme = ui.Theme;
        float knobSize = Ui<TMsg>.SliderKnob;
        float fraction = state.Fraction;
        Element<TMsg> row = ui.Row(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Height(knobSize + 4)
            .MinWidth(knobSize * 4)
            .AlignItems(Align.Center)
            .Radius(10)
            .OnDrag(state.Drag, changed)
            .OnStep(state.Steps, changed)
            .Value(state.Value, state.Min, state.Max, state.KeyStep);
        using (ui.Open(row))
        {
            ui.Box().Grow(fraction).Height(4).Radius(2).Fill(theme.Accent);
            Element<TMsg> knob = Knob(ui, ui.Box().Size(knobSize, knobSize).Radius(knobSize / 2).Fill(theme.Knob));
            // Held, a knob on glass turns to a droplet of it; anywhere else it stays a solid knob.
            if (ui.IsOnGlass())
            {
                ui.Droplet(knob, state.Held);
            }

            ui.Box().Grow(1 - fraction).Height(4).Radius(2).Fill(theme.Track);
        }

        return row;
    }
}
