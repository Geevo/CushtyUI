using GpuCs.Compositing;

namespace GpuCs.UI;

/// <summary>What an element is, for an inspector: set from what it was described with and how it was laid out.</summary>
[Flags]
public enum ElementFlags
{
    None = 0,
    Text = 1 << 0,
    Clickable = 1 << 1,
    Scrolls = 1 << 2,
    Virtual = 1 << 3,
    StickToEnd = 1 << 4,
    ShowOnHover = 1 << 5,
    AlphaGroup = 1 << 6,
    TransformGroup = 1 << 7,
    Popup = 1 << 8,
    Draggable = 1 << 9,
    Animated = 1 << 10,
    Disabled = 1 << 11,
    Inert = 1 << 12,
    Clips = 1 << 13,
    Focused = 1 << 14,
    Hovered = 1 << 15,
}

/// <summary>
/// One element of a window's tree as an inspector shows it. <see cref="Id"/> is the element's place in the tree
/// (stable while it lives; its visual is <c>Id + 1</c>). <see cref="SourceFile"/> and <see cref="SourceLine"/> are the
/// app's call that described it and <see cref="SourceMember"/> the method it was in; a control's inner parts have
/// none (their nearest ancestor with one says where).
/// </summary>
public readonly record struct ElementInfo(
    int Id,
    int Parent,
    int Depth,
    long Key,
    string Kind,
    RectF Bounds,
    LayoutStyle Layout,
    PaintStyle Paint,
    Role Role,
    string? Label,
    string? Text,
    string? Tooltip,
    ElementFlags Flags,
    string? SourceFile,
    int SourceLine,
    string? SourceMember)
{
    /// <summary>The source file as shown: relative to the folder above the framework's <c>src</c> when it's in it.</summary>
    public string? SourceShort => SourceFile is { } f ? ElementInspection.ShortPath(f) : null;

    /// <summary>
    /// The element's key as described: <c>#3</c> for <c>Key(3)</c>, <c>#3L</c> for a long, <c>"…"</c> for a string
    /// (only its hash is kept), empty when it has none (it is matched by its place among its siblings).
    /// </summary>
    public string KeyText => ElementInspection.KeyText(Key);
}

/// <summary>A window's element tree as an inspector reads it, whatever the app's message type.</summary>
public interface IElementInspector
{
    /// <summary>Changes whenever the tree is described again: read it again when it moves on.</summary>
    int InspectVersion { get; }

    /// <summary>The root (0) once the tree has one, else -1.</summary>
    int InspectRoot { get; }

    /// <summary>The first child of <paramref name="id"/>, or -1. Popups are children of what they belong to.</summary>
    int InspectFirstChild(int id);

    /// <summary>The next sibling of <paramref name="id"/>, or -1.</summary>
    int InspectNextSibling(int id);

    /// <summary>The element <paramref name="id"/>, if it lives.</summary>
    bool TryInspect(int id, out ElementInfo info);

    /// <summary>The element a hit-tested visual belongs to, or -1.</summary>
    int ElementOfVisual(int visualId);

    /// <summary>
    /// Outlines <paramref name="id"/> in the window, over everything and never hit by the pointer, where it is
    /// presented now (scrolled and moved); -1 takes the outline away. Call <see cref="RefreshHighlight"/> as what's
    /// presented changes (a scroll) to keep it on the element.
    /// </summary>
    void Highlight(int id);

    /// <summary>Moves the outline to where its element is presented now, if that changed.</summary>
    void RefreshHighlight();
}

/// <summary>Helpers shared by inspectors.</summary>
public static class ElementInspection
{
    /// <summary>The visual id of the inspector's outline: at the top of the range no element uses, never hit.</summary>
    public const int HighlightVisualId = Compositor.InertVisualIds + 1;

    /// <summary>
    /// A key as described: <c>#3</c> for <c>Key(3)</c>, <c>#3L</c> for a long, <c>"…"</c> for a string (only its hash
    /// is kept), empty for none. Morph keys are kept the same way.
    /// </summary>
    public static string KeyText(long key) => ((ulong)key >> 62) switch
    {
        1 => "#" + (int)(uint)key,
        3 => "#" + (key & 0x3FFF_FFFF_FFFF_FFFFL) + "L",
        2 => "\"…\"",
        _ => "",
    };

    /// <summary><paramref name="file"/> relative to the folder above the framework's <c>src</c>, when it's in it.</summary>
    public static string ShortPath(string file)
    {
        string root = Ui<NoMessage>.SourceRoot;
        if (root.Length > 0 && file.StartsWith(root, StringComparison.Ordinal)) return file[root.Length..];
        return file.StartsWith("/_/", StringComparison.Ordinal) ? file[3..] : file;
    }

    private struct NoMessage;
}

public sealed partial class ElementTree<TMsg> : IElementInspector
{
    private readonly record struct SourceRef(string? File, int Line, string? Member);

    private int _highlight = -1;
    private RectF _highlightAt;
    private bool _highlightShown;

    public int InspectVersion => (int)_generation;

    public int InspectRoot => NodeCount > 0 && _nodes[0].Alive ? 0 : -1;

    public int InspectFirstChild(int id) => Lives(id) ? _nodes[id].FirstChild : -1;

    public int InspectNextSibling(int id) => Lives(id) ? _nodes[id].NextSibling : -1;

    private bool Lives(int id) => id >= 0 && id < _nodes.Length && _nodes[id].Alive;

    public int ElementOfVisual(int visualId) => Lives(visualId - 1) ? visualId - 1 : -1;

    public bool TryInspect(int id, out ElementInfo info)
    {
        info = default;
        if (!Lives(id)) return false;
        ref Node node = ref _nodes[id];
        int depth = 0;
        for (int p = node.Parent; p >= 0; p = _nodes[p].Parent) depth++;
        ElementFlags flags = ElementFlags.None;
        if (node.HasText) flags |= ElementFlags.Text;
        if (node.HasClick) flags |= ElementFlags.Clickable;
        if (node.Layout.Scroll != ScrollMode.None) flags |= ElementFlags.Scrolls;
        if (node.Layout.Clip) flags |= ElementFlags.Clips;
        if (node.Virtual) flags |= ElementFlags.Virtual;
        if (node.Layout.StickToEnd) flags |= ElementFlags.StickToEnd;
        if (node.Paint.ShowOnHover) flags |= ElementFlags.ShowOnHover;
        if (node.AlphaGroup) flags |= ElementFlags.AlphaGroup;
        if (node.TransformGroup) flags |= ElementFlags.TransformGroup;
        if (node.Overlay) flags |= ElementFlags.Popup;
        if (node.Draggable) flags |= ElementFlags.Draggable;
        if (node.Animated) flags |= ElementFlags.Animated;
        if (node.Disabled) flags |= ElementFlags.Disabled;
        if (node.Inert) flags |= ElementFlags.Inert;
        if (FocusedVisualId == id + 1) flags |= ElementFlags.Focused;
        if (HoveredVisualId == id + 1) flags |= ElementFlags.Hovered;
        string? text = node.HasText && _texts[id] is { } layout ? layout.Text.ToString() : null;
        info = new ElementInfo(id, node.Parent, depth, node.Key, KindOf(id), PresentedBounds(id), node.Layout, node.Paint,
            node.Role, _labels[id], text, _tooltips[id], flags, _sources[id].File, _sources[id].Line, _sources[id].Member);
        return true;
    }

    // A name for what the element is: the control part it is, else what it holds or how it lays out.
    private string KindOf(int n)
    {
        ref Node node = ref _nodes[n];
        if (node.Part != ControlPart.None) return node.Part.ToString();
        if (n == 0) return "Root";
        // A control made as one element (a button is a text with a click): what it is to the user.
        if (node.Role is not (Role.None or Role.Text or Role.Group or Role.Decoration or Role.Image)) return node.Role.ToString();
        if (node.IsSpan) return "Span";
        if (node.IsParagraph) return "Paragraph";
        if (_editors[n] != null) return "TextField";
        if (node.HasText) return "Text";
        if (_images[n] != null) return "Image";
        if (node.SentPathId != 0) return "Icon";
        if (node.SentPlotId != 0) return "Plot";
        if (node.Overlay) return "Popup";
        if (node.Layout.Grid) return "Grid";
        if (node.Virtual) return "List";
        return node.Layout.Direction == Axis.Row ? "Row" : "Column";
    }

    // Where the element is on screen now: its presented bounds, else its layout scrolled by the scrollers above it.
    private RectF PresentedBounds(int n)
    {
        ref Node node = ref _nodes[n];
        RectF bounds = node.HasSentRect ? node.SentRect : node.Rect;
        if (Snapshot == null) return bounds;
        if (Snapshot.TryGetEntry(n + 1, out PresentationSnapshot.Entry entry))
        {
            if (entry.Transform != 0 && Snapshot.TryGetScreenBounds(n + 1, out RectF screen) && screen.Width > 0 && screen.Height > 0) return screen;
            return entry.Bounds;
        }
        for (int p = node.Parent; p >= 0; p = _nodes[p].Parent)
            if (_nodes[p].Layout.Scroll != ScrollMode.None && Snapshot.TryGetScrollOffset(p + 1, out System.Numerics.Vector2 offset))
                bounds = new RectF(bounds.X - offset.X, bounds.Y - offset.Y, bounds.Width, bounds.Height);
        return bounds;
    }

    public void Highlight(int id)
    {
        if (!Lives(id)) id = -1;
        _highlight = id;
        if (id < 0)
        {
            if (_highlightShown) Send(CompositorCommand.Remove(ElementInspection.HighlightVisualId, _now));
            _highlightShown = false;
            return;
        }
        int v = ElementInspection.HighlightVisualId;
        if (!_highlightShown)
        {
            Send(CompositorCommand.Create(v, _now));
            Send(CompositorCommand.Order(v, int.MaxValue, _now));
            Send(CompositorCommand.Set(v, VisualProperty.Fill, new System.Numerics.Vector4(0.25f, 0.55f, 1f, 0.18f), _now));
            Send(CompositorCommand.Set(v, VisualProperty.BorderWidth, new System.Numerics.Vector4(1.5f, 0, 0, 0), _now));
            Send(CompositorCommand.Set(v, VisualProperty.BorderColor, new System.Numerics.Vector4(0.3f, 0.6f, 1f, 1f), _now));
            _highlightShown = true;
            _highlightAt = default;
        }
        RefreshHighlight();
    }

    public void RefreshHighlight()
    {
        if (!_highlightShown) return;
        if (!Lives(_highlight))
        {
            Highlight(-1);
            return;
        }
        RectF at = PresentedBounds(_highlight);
        if (at == _highlightAt) return;
        _highlightAt = at;
        Send(CompositorCommand.Set(ElementInspection.HighlightVisualId, VisualProperty.Bounds,
            new System.Numerics.Vector4(at.X, at.Y, at.Width, at.Height), _now));
    }
}
