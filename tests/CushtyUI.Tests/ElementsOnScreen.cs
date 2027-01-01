using System.Numerics;
using CushtyUI.Compositing;

namespace CushtyUI.Tests;

/// <summary>Elements put on a screen by hand, for the classes that work on them with no tree.</summary>
internal sealed class ElementsOnScreen : ICompositorSink
{
    public readonly Nodes Nodes = new();
    public readonly Sender Sender;
    public readonly OnScreen OnScreen;
    public readonly Popups Popups;
    public readonly List<CompositorCommand> Commands = [];
    public readonly int Window;
    private readonly Dictionary<int, Vector2> _scrolled = [];

    public ElementsOnScreen(float width, float height)
    {
        Sender = new Sender(this);
        OnScreen = new OnScreen(Nodes, new());
        Popups = new Popups(Nodes);
        Window = Add(-1, new RectF(0, 0, width, height));
    }

    public PresentationSnapshot Snapshot => OnScreen.Snapshot!;

    public int Add(int parent, RectF rect)
    {
        int node = Nodes.Add(parent, Nodes.Count);
        Nodes[node].Rect = Nodes[node].SentRect = rect;
        Nodes[node].HasRect = Nodes[node].HasSentRect = true;
        if (parent >= 0)
        {
            PutLast(node, parent);
        }

        return node;
    }

    private void PutLast(int node, int parent)
    {
        if (Nodes[parent].FirstChild < 0)
        {
            Nodes[parent].FirstChild = node;
            return;
        }

        int last = Nodes[parent].FirstChild;
        while (Nodes[last].NextSibling >= 0)
        {
            last = Nodes[last].NextSibling;
        }

        Nodes[last].NextSibling = node;
    }

    /// <summary>Makes a pane of an element: it scrolls down, with this much in it, and has a bar.</summary>
    public int AddPane(int parent, RectF rect, float contentHeight)
    {
        int pane = Add(parent, rect);
        Nodes[pane].Layout.Scroll = ScrollMode.Vertical;
        Nodes[pane].Layout.Scrollbar = 6;
        Nodes[pane].SentExtent = new Vector2(rect.Width, contentHeight);
        Nodes[pane].HasSentExtent = true;
        return pane;
    }

    public int AddDialog(int parent, RectF rect)
    {
        int dialog = Add(parent, rect);
        Nodes[dialog].Overlay = Nodes[dialog].Modal = true;
        Popups.Open.Add(dialog);
        return dialog;
    }

    public void ScrollTo(int pane, float y)
    {
        _scrolled[pane] = new Vector2(0, y);
        Present();
    }

    /// <summary>Presents every element where it's laid out, what's scrolled apart.</summary>
    public void Present()
    {
        var snapshot = new PresentationSnapshot();
        Span<PresentationSnapshot.Entry> entries = snapshot.BeginWrite(Nodes.HighWater);
        for (int node = 0; node < Nodes.HighWater; node++)
        {
            entries[node] = new PresentationSnapshot.Entry(node + 1, Nodes[node].Rect, 1, RectF.Infinite);
        }

        foreach ((int pane, Vector2 offset) in _scrolled)
        {
            snapshot.AddScroll(pane + 1, offset);
        }

        snapshot.EndWrite(Nodes.HighWater);
        OnScreen.Snapshot = snapshot;
    }

    /// <summary>The elements sent a command since this was last asked, in order.</summary>
    public int[] TakeScrolled()
    {
        int[] scrolled = [.. Commands.Select(command => command.VisualId - 1)];
        Commands.Clear();
        return scrolled;
    }

    void ICompositorSink.Send(in CompositorCommand command) => Commands.Add(command);

    void ICompositorSink.SendGlyphs(int visual, ReadOnlySpan<PlacedGlyph> glyphs) { }
}
