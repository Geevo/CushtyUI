using System.Numerics;
using CushtyUI.Motion;

namespace CushtyUI;

// What a control on glass draws: its selection as a droplet that moves between its items.
public sealed partial class Ui<TMsg> where TMsg : struct
{
    /// <summary>
    /// Whether what is being described sits on glass: a control there shows its selection as a droplet.
    /// </summary>
    public bool IsOnGlass()
    {
        for (int i = _depth - 1; i >= 0; i--)
        {
            if (Items[_stack[i]].Paint.IsGlass)
            {
                return true;
            }
        }

        return false;
    }

    internal void MoveAfter(int moved, int sibling)
    {
        if (moved == sibling || Items[sibling].NextSibling == moved)
        {
            return;
        }

        ref ElementDesc<TMsg> parent = ref Items[_stack[_depth - 1]];
        int before = -1;
        for (int child = parent.FirstChild; child >= 0 && child != moved; child = Items[child].NextSibling)
        {
            before = child;
        }

        if (before < 0 && parent.FirstChild != moved)
        {
            throw new InvalidOperationException("MoveAfter() orders the children of the element that is open.");
        }

        int after = Items[moved].NextSibling;
        if (before >= 0)
        {
            Items[before].NextSibling = after;
        }
        else
        {
            parent.FirstChild = after;
        }

        if (after < 0)
        {
            parent.LastChild = before;
        }

        Items[moved].NextSibling = Items[sibling].NextSibling;
        Items[sibling].NextSibling = moved;
        if (parent.LastChild == sibling)
        {
            parent.LastChild = moved;
        }
    }

    /// <summary>
    /// What the innermost open container is, for a control that adapts to the one it is described in (a tab in a
    /// sidebar, the first segment adding the track's pill).
    /// </summary>
    public OpenContainer Parent
    {
        get
        {
            if (_depth == 0)
            {
                return default;
            }

            ref ElementDesc<TMsg> parent = ref Items[_stack[_depth - 1]];
            ref readonly ControlDesc control = ref Controls[parent.Control];
            float? fixedHeight = parent.Layout.Height.Kind == SizeKind.Fixed ? parent.Layout.Height.Value : null;
            return new OpenContainer(
                control.Roving, parent.Layout.Direction, parent.ChildCount, control.TabLook, control.AccentPill,
                fixedHeight, control.State);
        }
    }

    /// <summary>Notification message attached to the innermost open container, if any.</summary>
    public TMsg ParentClick => _depth > 0 ? ClickOf(_stack[_depth - 1]) : default;

    /// <summary>Room each end of a droplet tab list leaves for the droplet to overshoot (logical px).</summary>
    public const float DropletRoom = 10;

    /// <summary>
    /// A selection indicator of glass: a lens over the control that slides, stretching, to the selected part and
    /// lands with a wobble. Placed by layout like a tab underline once marked with
    /// <see cref="Element{TMsg}.SelectionIndicator"/>; with reduced transparency it is a raised pill.
    /// </summary>
    public Element<TMsg> SelectionDroplet(float radius)
    {
        Element<TMsg> drop = BoxCore().Absolute(0, 0).Radius(radius)
            .Animate(new SpringSpec(Theme.Spring.Duration, Math.Max(Theme.Spring.Bounce, 0.28))).Role(Role.Decoration);
        if (ReducedTransparency)
        {
            return drop.Fill(Theme.IsDark ? Theme.Track : Theme.RaisedSurface);
        }

        GlassStyle look = Theme.Glass.Clear();
        // Lit a little over what it is on, so it reads as a lens on dark glass as on light.
        var tint = new ColorF(1, 1, 1, Theme.IsDark ? 0.10f : 0.45f);
        return drop.Glass(look with { Tint = tint });
    }

    /// <summary>How much a held knob swells as it turns into a droplet, across and up.</summary>
    public static readonly Vector2 DropletSwell = new(1.9f, 1.45f);

    /// <summary>
    /// Makes <paramref name="knob"/> glass under its solid fill: held, the fill clears and it swells into a droplet
    /// the track shows through, bent at its rim, and let go it settles back with a wobble. Opaque, it draws as a
    /// plain fill and costs no backdrop. The knob keeps its own shadow.
    /// </summary>
    public Element<TMsg> Droplet(Element<TMsg> knob, bool held)
    {
        if (ReducedTransparency)
        {
            return knob;
        }

        GlassStyle look = Theme.Glass.Clear();
        BoxShadow shadow = Items[knob.Index].Paint.HasShadow
            ? Extras[Items[knob.Index].Extras].Shadow
            : default; // the knob's own, not glass's
        knob.Glass(look);
        knob.Shadow(in shadow);
        knob.Fill(held ? look.Tint : Theme.Knob).PaintSpring(DropletSpring);
        return held ? knob.Scale(DropletSwell.X, DropletSwell.Y) : knob;
    }

    /// <summary>The spring a knob turns into a droplet and back on: quick, with a wobble.</summary>
    public static readonly SpringSpec DropletSpring = new(0.42, 0.32);
}
