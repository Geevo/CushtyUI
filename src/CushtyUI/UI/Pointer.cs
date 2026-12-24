namespace CushtyUI;

/// <summary>
/// What the pointer is over and what it pressed. A press lasts until its release, wherever the pointer goes between.
/// Which elements show a hover or take a press is the tree's to find, as is what to repaint: what moves the hover or
/// ends a press gives back the element that had it. It acts on nothing of itself and draws nothing.
/// </summary>
internal sealed class Pointer(Nodes nodes)
{
    // The menu or list whose hover a key cleared, as the keyboard moved its focus off what the pointer rests on, or
    // -1: two items lit, one by the pointer and one by the keyboard, would leave which one Enter takes unclear.
    private int _stilledIn = -1;

    /// <summary>The element that shows the hover, or -1.</summary>
    public int Hovered { get; private set; } = -1;

    /// <summary>The hover last went from one element straight to another, not from or to nothing.</summary>
    public bool HoverPassed { get; private set; }

    /// <summary>The topmost element under the pointer, whether it shows a hover or not, or -1.</summary>
    public int Hit { get; private set; } = -1;

    /// <summary>The element under the pointer, or round it, that shows its ShowOnHover elements, or -1.</summary>
    public int RevealGroup { get; private set; } = -1;

    /// <summary>The ShowOnHover elements last went from one group straight to another.</summary>
    public bool RevealPassed { get; private set; }

    /// <summary>The element whose tooltip applies where the pointer is, or -1.</summary>
    public int TooltipOwner { get; set; } = -1;

    /// <summary>The element pressed and not yet released, or -1.</summary>
    public int Pressed { get; private set; } = -1;

    /// <summary>A control acted on the press as it came, so its release is no click.</summary>
    public bool IsPressTaken { get; private set; }

    /// <summary>Where the last press landed, or what held it since it went: shortcuts are looked for from there.
    /// </summary>
    public int LastPress { get; private set; } = -1;

    /// <summary>Whether the hover is on <paramref name="node"/> or inside it.</summary>
    public bool IsIn(int node) => Hovered >= 0 && nodes.IsInside(Hovered, node);

    /// <summary>
    /// The pointer is over <paramref name="hit"/>, and <paramref name="target"/> is what would show its hover. False
    /// when that has it already; <paramref name="left"/> is what had it. With <paramref name="still"/> the pointer
    /// hasn't moved but what is under it may have, and a hover a key cleared (<see cref="Still"/>) stays cleared.
    /// </summary>
    public bool MoveTo(int hit, int target, bool still, out int left)
    {
        Hit = hit;
        if (still && _stilledIn >= 0 && target >= 0 && nodes.IsInside(target, _stilledIn))
        {
            target = -1;
        }
        else
        {
            _stilledIn = -1;
        }

        left = Hovered;
        if (target == left)
        {
            return false;
        }

        Hovered = target;
        HoverPassed = left >= 0 && target >= 0;
        return true;
    }

    /// <summary>
    /// The hover goes to <paramref name="node"/> with no move of the pointer's: to what a drag would drop on, or with
    /// -1 from an element that can no longer have it. Returns what had it.
    /// </summary>
    public int Hover(int node)
    {
        int left = Hovered;
        Hovered = node;
        return left;
    }

    /// <summary>
    /// A key moved the focus inside <paramref name="container"/>, a menu or list: its item under the pointer stops
    /// looking hovered until the pointer moves, as GTK, Qt and the web do. Returns that item, or -1 for none.
    /// </summary>
    public int Still(int container)
    {
        if (!IsIn(container))
        {
            return -1;
        }

        _stilledIn = container;
        HoverPassed = false;
        return Hover(-1);
    }

    /// <summary>
    /// <paramref name="group"/> shows its ShowOnHover elements, or nothing does for -1. False when it does already;
    /// <paramref name="left"/> is the group that did.
    /// </summary>
    public bool Reveal(int group, out int left)
    {
        left = RevealGroup;
        if (group == left)
        {
            return false;
        }

        RevealGroup = group;
        RevealPassed = left >= 0 && group >= 0;
        return true;
    }

    /// <summary>
    /// A press landed on <paramref name="hit"/>, and <paramref name="target"/> is what it presses, or -1.
    /// </summary>
    public void Press(int hit, int target)
    {
        LastPress = hit;
        Hold(target);
    }

    /// <summary>
    /// <paramref name="node"/> is pressed by a press that is its own: one it drags by, or with
    /// <paramref name="taken"/> one a control has acted on.
    /// </summary>
    public void Hold(int node, bool taken = false)
    {
        Pressed = node;
        IsPressTaken = taken;
    }

    /// <summary>The press is over, or given up. Returns what was pressed, or -1.</summary>
    public int Release()
    {
        int pressed = Pressed;
        Hold(-1);
        return pressed;
    }

    /// <summary>Element <paramref name="index"/> is going: the pointer is not on it, nor did it press it.</summary>
    public void Forget(int index)
    {
        if (Hovered == index)
        {
            Hovered = -1;
        }

        if (_stilledIn == index)
        {
            _stilledIn = -1;
        }

        if (Hit == index)
        {
            Hit = -1;
        }

        if (RevealGroup == index)
        {
            RevealGroup = -1;
        }

        if (TooltipOwner == index)
        {
            TooltipOwner = -1;
        }

        if (Pressed == index)
        {
            Release();
        }

        if (LastPress == index)
        {
            int parent = nodes[index].Parent;
            LastPress = parent >= 0 && nodes[parent].Alive ? parent : -1;
        }
    }
}
