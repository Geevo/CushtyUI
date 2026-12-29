using System.Runtime.CompilerServices;
using CushtyUI.Imaging;
using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI;

// The elements a page is made of: boxes, rows, columns, grids, dividers, text, images, icons, plots and fields.
public sealed partial class Ui<TMsg> where TMsg : struct
{
    /// <summary>
    /// Adds a child to the currently open element. Defaults: column, auto size, stretch, transparent.
    /// </summary>
    /// <remarks>Use a <c>Row()</c> or <c>Column()</c> in a <c>using</c> block for a box that holds children.</remarks>
    private Element<TMsg> BoxCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return new(this, AddChild());
    }

    /// <summary>A 1 px horizontal decorative divider filled with <see cref="Theme.Border"/>.</summary>
    private Element<TMsg> DividerCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return BoxCore().Decorative().FillWidth().Height(1).Fill(Theme.Border);
    }

    /// <summary>
    /// A shortcut's keys as the theme draws them: "Ctrl+Shift+P" in muted text, or with <see cref="Theme.KeyCaps"/> a
    /// cap each. For a list of an app's shortcuts; menus, the command palette and tooltips draw theirs with it.
    /// </summary>
    private Element<TMsg> ShortcutKeysCore(
        KeyChord chord,
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") =>
        ShortcutKeysOf(chord, Theme.MutedText, Theme.Well, callerFile, callerLine, callerMember);

    // The keys in a text colour and, as caps, on a fill: a tooltip's are its own colours.
    private Element<TMsg> ShortcutKeysOf(
        KeyChord chord, ColorF text, ColorF capFill, string callerFile = "", int callerLine = 0,
        string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> keys = BoxCore().Direction(Axis.Row).Gap(3).AlignItems(Align.Center).Decorative();
        if (chord.IsNone)
        {
            return keys;
        }

        Span<char> name = stackalloc char[32];
        using (Open(keys))
        {
            if (!Theme.KeyCaps)
            {
                Text(name[..chord.Format(name)]).Id(0).TextColor(text);
                return keys;
            }

            int cap = 0;
            ReadOnlySpan<KeyModifiers> order = KeyChord.MacStyle
                ? KeyChord.MacOrder
                : [KeyModifiers.Ctrl, KeyModifiers.Alt, KeyModifiers.Shift, KeyModifiers.Meta];
            foreach (KeyModifiers modifier in order)
            {
                if ((chord.Modifiers & modifier) != 0)
                {
                    string sign = KeyChord.MacStyle ? KeyChord.MacModifierName(modifier) : ModifierName(modifier);
                    KeyCap(sign, cap++, text, capFill);
                }
            }

            KeyCap(name[..new KeyChord(chord.Key).Format(name)], cap, text, capFill);
        }

        return keys;
    }

    private void KeyCap(ReadOnlySpan<char> key, int cap, ColorF text, ColorF fill)
    {
        using (Open(BoxCore().Id(cap + 1).Height(20).MinWidth(20).PadX(5).Radius(4).Fill(fill)
            .Border(1, Theme.Border.WithAlpha(Theme.Border.A * 0.6f))
            .AlignItems(Align.Center).Justify(Justify.Center)))
        {
            Text(key).FontSize(Theme.CaptionSize).TextColor(text);
        }
    }

    private static string ModifierName(KeyModifiers modifier) => modifier switch
    {
        KeyModifiers.Ctrl => "Ctrl",
        KeyModifiers.Alt => "Alt",
        KeyModifiers.Shift => "Shift",
        _ => "Super",
    };

    /// <summary>A 1 px vertical decorative divider filled with <see cref="Theme.Border"/>.</summary>
    private Element<TMsg> VDividerCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return BoxCore().Decorative().Width(1).FillHeight().Fill(Theme.Border);
    }

    /// <summary>A horizontal container.</summary>
    private Element<TMsg> RowCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return BoxCore().Direction(Axis.Row);
    }

    /// <summary>A vertical container.</summary>
    private Element<TMsg> ColumnCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return BoxCore().Direction(Axis.Column);
    }

    /// <summary>
    /// What the window is showing: a column that fills the room it is given and is the window's main landmark,
    /// named <paramref name="title"/> for a screen reader, and the window's title (its title bar, the task switcher)
    /// while it is rendered. One a window: a view that navigates gives each of its pages its own title in it.
    /// </summary>
    private Element<TMsg> ContentCore(
        string title, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        WindowTitle(title);
        return BoxCore().Direction(Axis.Column).Role(Role.Main).Label(title).Grow();
    }

    /// <summary>A liquid group laid out as a row: see <see cref="Element{TMsg}.Liquid"/>.</summary>
    public Element<TMsg> Liquid(
        float blend = 24, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return RowCore().Liquid(blend);
    }

    /// <summary>
    /// A grid: give it <c>Columns(...)</c> and <c>Rows(...)</c> tracks; children go in the next free cell row by
    /// row, or where <c>Cell(column, row)</c> puts them. Rows past the last one given are added as needed,
    /// sized <see cref="Track.Auto"/>. Children stretch to their cell unless they set a size and the grid an
    /// <c>AlignItems</c>. <c>Gap(g)</c> spaces rows and columns, <c>Gap(column, row)</c> each.
    /// </summary>
    /// <example><code>
    /// using (ui.Grid().Columns(Track.Px(120), Track.Fr(1)).Gap(8))
    /// {
    ///     ui.Text("Name"); ui.TextField(name, Msg.Name);
    ///     ui.Text("Notes"); ui.TextField(notes, Msg.Notes);
    /// }
    /// </code></example>
    private Element<TMsg> GridCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> element = BoxCore();
        Items[element.Index].Layout.Grid = true;
        return element;
    }

    internal int AppendTracks(ReadOnlySpan<Track> tracks)
    {
        if (TrackCount + tracks.Length > Tracks.Length)
        {
            Array.Resize(ref Tracks, Math.Max(Tracks.Length * 2, TrackCount + tracks.Length));
        }

        int start = TrackCount;
        tracks.CopyTo(Tracks.AsSpan(start));
        TrackCount += tracks.Length;
        return start;
    }

    internal void AppendTracks(int count, Track track)
    {
        if (TrackCount + count > Tracks.Length)
        {
            Array.Resize(ref Tracks, Math.Max(Tracks.Length * 2, TrackCount + count));
        }

        Tracks.AsSpan(TrackCount, count).Fill(track);
        TrackCount += count;
    }

    /// <summary>A flexible, invisible gap that takes remaining space along the parent's main axis.</summary>
    private Element<TMsg> SpacerCore(
        float weight = 1, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return BoxCore().Grow(weight);
    }

    /// <summary>A text element. Its characters are copied into the pass's arena (no allocation once warm).</summary>
    private Element<TMsg> TextCore(
        string text, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return Text(text.AsSpan());
    }

    /// <summary>A text element. Its characters are copied into the pass's arena (no allocation once warm).</summary>
    private Element<TMsg> TextCore(
        ReadOnlySpan<char> text, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        int start = CharCount;
        AppendChars(text);
        return NewText(start);
    }

    /// <summary>
    /// An image (<paramref name="source"/> is app state: create it once, not in Render). Its natural size is the
    /// image's size in logical px; with only a width or a height set, the other follows the aspect ratio.
    /// Drawn in the element's whole box (padding doesn't inset it) by <c>Fit</c> (default
    /// <see cref="ImageFit.Contain"/>), clipped to <c>Radius</c>, and smoothed when it's enlarged unless
    /// <c>Pixelated()</c>. Nothing is drawn while it loads or if it failed;
    /// it lays out again when it finishes. Give it a <c>Label</c>, or <c>Role(Role.Decoration)</c> if it
    /// says nothing.
    /// </summary>
    private Element<TMsg> ImageCore(
        ImageSource source, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        ArgumentNullException.ThrowIfNull(source);
        Element<TMsg> element = BoxCore();
        Pictures.Of(ref Items[element.Index].Picture, ref Items[element.Index].Parts).Image = source;
        return element;
    }

    /// <summary>
    /// A native GPU target inside the element. Give it a size and a label. Use a stable factory, for example
    /// <c>static () =&gt; new ModelView()</c>. Each visible target owns its instance on the render thread.
    /// Pass an immutable snapshot as <paramref name="state"/>. A new reference redraws the picture.
    /// Set <paramref name="animate"/> to keep drawing while visible. Hosts without native GPU surfaces
    /// draw only the element's fill.
    /// </summary>
    private Element<TMsg> GpuSurfaceCore(
        Func<IGpuSurface> create, object? state, bool animate, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        ArgumentNullException.ThrowIfNull(create);
        Element<TMsg> element = BoxCore();
        ref ElementDesc<TMsg> desc = ref Items[element.Index];
        Pictures.Of(ref desc.Picture, ref desc.Parts).Surface = new(create, state, animate);
        Semantics.Of(ref desc.Semantics, ref desc.Parts).Role = Role.Image;
        return element;
    }

    /// <summary>
    /// A vector icon drawn in the text colour (<c>TextColor</c>, the theme's Text unless set, animated like text), its
    /// view box fitted into the element's box (aspect kept, centred). Its natural size is the view box size in logical
    /// px; with only a width or a height set, the other follows the aspect ratio. Rasterized once per size on the
    /// render thread, so it is sharp at any scale. Give it a <c>Label</c>, or <c>Role(Role.Decoration)</c> if it says
    /// nothing.
    /// </summary>
    private Element<TMsg> IconCore(
        VectorPath path, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        ArgumentNullException.ThrowIfNull(path);
        if (path.TurnsRound && AppLanguage.IsRightToLeft)
        {
            path = path.Turned; // an arrow points along the line, which runs right to left
        }

        Element<TMsg> element = BoxCore();
        // A themed icon in this theme's colours.
        Pictures.Of(ref Items[element.Index].Picture, ref Items[element.Index].Parts).IconPath = path.ForTheme(Theme);
        Items[element.Index].Paint.TextColor = Theme.Text; // drawn in the text colour, which a box has none of
        return element;
    }

    /// <summary>
    /// A line chart of <paramref name="series"/> (app state: changed in place, the same instance every render), drawn
    /// on the GPU across the element's box: <paramref name="lineWidth"/> logical px wide in the text colour
    /// (<c>TextColor</c>, animated like text), and under it the same colour at <paramref name="area"/> opacity fading
    /// to nothing at the bottom edge, or as strong all the way down where <paramref name="fade"/> is false. A value of
    /// <see cref="float.NaN"/> leaves a gap in both. The points are sent again only when the series changes. Give it a
    /// size, and a <c>Label</c> that says what it shows.
    /// </summary>
    private Element<TMsg> PlotCore(
        PlotSeries series, float lineWidth = 2, float area = 0, bool fade = true,
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        ArgumentNullException.ThrowIfNull(series);
        Element<TMsg> element = BoxCore();
        ref ElementDesc<TMsg> desc = ref Items[element.Index];
        ref PictureDesc picture = ref Pictures.Of(ref desc.Picture, ref desc.Parts);
        picture.Plot = series;
        picture.PlotWidth = lineWidth;
        picture.PlotArea = area;
        picture.PlotEven = !fade;
        Semantics.Of(ref desc.Semantics, ref desc.Parts).Role = Role.Image;
        return element;
    }

    /// <summary>
    /// An editable text field showing <paramref name="editor"/> (app state: the same instance every
    /// render). Clicking focuses it; while focused it takes typing, IME composition, caret and
    /// selection keys, clipboard and undo. Caret moves and selection need no re-render; text changes
    /// re-render, re-shaping only this field. Single-line unless <see cref="TextEditor.Multiline"/>,
    /// which also wraps. Give it a width (or <c>Grow</c>): an auto-width field sizes to its text. A single-line
    /// field clips its text and may shrink below it in a row short of room (its least width is 0, as an
    /// <c>&lt;input&gt;</c>'s is), so a long text scrolls in the field rather than widening it.
    /// </summary>
    private Element<TMsg> TextFieldCore(
        TextEditor editor, string? placeholder = null, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return MakeField(editor, placeholder, masked: false);
    }

    private Element<TMsg> MakeField(TextEditor editor, string? placeholder, bool masked)
    {
        int start = CharCount;
        ReadOnlySpan<char> text = editor.Text, preedit = editor.Preedit;
        bool readsEditor = false;
        bool showPlaceholder = text.IsEmpty && preedit.IsEmpty && !string.IsNullOrEmpty(placeholder);
        if (showPlaceholder)
        {
            AppendChars(placeholder);
        }
        else if (masked)
        {
            // A dot for each UTF-16 unit, so caret and selection indices are the same in the dots as in the text.
            int count = text.Length + preedit.Length;
            EnsureChars(count);
            FreeChars[..count].Fill('\u2022');
            CharCount += count;
        }
        else if (preedit.IsEmpty)
        {
            readsEditor = true; // as it is, a long document not copied each render
        }
        else
        {
            // The composition is shown inline at the caret until the IME commits it.
            AppendChars(text[..editor.Caret]);
            AppendChars(preedit);
            AppendChars(text[editor.Caret..]);
        }

        Element<TMsg> element = NewText(start);
        ref ElementDesc<TMsg> desc = ref Items[element.Index];
        ref FieldDesc field = ref Fields.Of(ref desc.Field, ref desc.Parts);
        field.Editor = editor;
        field.Masked = masked;
        field.ReadsEditor = readsEditor;
        field.ShowsPlaceholder = showPlaceholder;
        ref SemanticsDesc semantics = ref Semantics.Of(ref desc.Semantics, ref desc.Parts);
        semantics.Role = Role.TextField;
        semantics.Label = placeholder; // the name until Label() or LabelledBy() gives a better one
        semantics.LabelIsFallback = true;
        desc.Text.Wrap = editor.Multiline;
        desc.Text.Top = editor.Multiline;
        if (editor.Multiline)
        {
            // It grows with its text; given a height or a max, it scrolls the rest, with a bar as any scroller has.
            desc.Layout.Scroll = ScrollMode.Vertical;
            desc.Layout.Scrollbar = 6;
        }
        else
        {
            // As an <input>: what it holds neither widens it past the room it is given, nor is drawn past its
            // edges as it scrolls to the caret.
            desc.Layout.MinWidth = 0;
            desc.Layout.MinWidthGiven = true;
            desc.Layout.Clip = true;
        }

        desc.Layout.Padding = Edges.Symmetric(8, 6);
        desc.Paint.Fill = Theme.Field;
        desc.Paint.BorderWidth = 1;
        desc.Paint.BorderColor = Theme.FieldBorder;
        desc.Paint.Radius = Theme.Radius;
        return element;
    }
}
