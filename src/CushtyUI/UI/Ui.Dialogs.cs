using System.ComponentModel;
using System.Numerics;
using System.Runtime.CompilerServices;
using CushtyUI.Imaging;
using CushtyUI.Platform;

namespace CushtyUI;

// What opens over the page: dialogs, popups and tooltips, the middle-scroll mark, and the window's shortcuts.
public sealed partial class Ui<TMsg> where TMsg : struct
{
    /// <summary>
    /// A dialog: a card centred in the window over a scrim that covers the rest. It is modal: presses on the scrim
    /// go nowhere, and the keyboard stays inside it. Escape sends its <c>OnDismiss</c>. Opening it focuses its first
    /// single-line text field, or else its <c>Default()</c> button, or else its first focusable element; Enter presses
    /// the default button; closing it gives the focus back. It is as wide as its content, from 320 to 480 px, or the
    /// <c>Width</c> it is given. A <c>DialogTitle</c> inside it names it, or else a
    /// <c>Label</c> or <c>LabelledBy</c>.
    /// Describe it while it is open, anywhere:
    /// <c>using (ui.Dialog().OnDismiss(Msg.Cancel).Label("Rename")) { ... }</c>.
    /// </summary>
    private Element<TMsg> DialogCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        // The scrim comes first, a sibling, so the card is drawn and hit above it.
        Element<TMsg> scrim = BoxCore().Fill(Theme.Scrim).Role(Role.Decoration);
        ref ElementDesc<TMsg> scrimDesc = ref Items[scrim.Index];
        ref OverlayDesc scrimOverlay = ref Overlays.Of(ref scrimDesc.Overlay, ref scrimDesc.Parts);
        scrimOverlay.Shown = true;
        scrimOverlay.Scrim = true;
        scrimDesc.Layout.Absolute = true;

        Element<TMsg> card = ColumnCore().Gap(12).Pad(20).Radius(12)
            .MinWidth(DialogMinWidth).MaxWidth(DialogMaxWidth)
            .Fill(Theme.RaisedSurface).Border(1, Theme.Border)
            .Shadow(0, 12, 32, new ColorF(0, 0, 0, Theme.IsDark ? 0.5f : 0.22f));
        ref ElementDesc<TMsg> cardDesc = ref Items[card.Index];
        ref OverlayDesc overlay = ref Overlays.Of(ref cardDesc.Overlay, ref cardDesc.Parts);
        overlay.Shown = true;
        overlay.Modal = true;
        cardDesc.Layout.Absolute = true;
        cardDesc.Layout.Scroll = ScrollMode.Vertical; // in a window too short for it, its contents scroll
        cardDesc.Layout.Clip = true;
        Semantics.Of(ref cardDesc.Semantics, ref cardDesc.Parts).Role = Role.Dialog;
        return card;
    }

    // How narrow and how wide a dialog is by its content. Each is a hair off a round number, which tells it from a
    // limit the app sets: a Width the app gives is held to its own limits only.
    internal static readonly float DialogMinWidth = MathF.BitIncrement(320);
    internal static readonly float DialogMaxWidth = MathF.BitIncrement(480);

    /// <summary>The id a dialog's title has, so the dialog is named by it.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public const string DialogTitleKey = "cushtyui.dialog.title";
    /// <summary>The id a dialog's text has, so the dialog is described by it.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public const string DialogTextKey = "cushtyui.dialog.text";

    /// <summary>Alpha multiplier used for placeholder text inside fields and rich editors.</summary>
    public const float PlaceholderAlpha = 0.45f;

    private static readonly VectorPath ChevronDownIcon =
        VectorPath.Parse("M7 10l5 5 5-5").WithStroke(2, LineCap.Round, LineJoin.Round);

    /// <summary>
    /// A popup anchored to the element it is described in (its parent): painted above everything,
    /// not clipped by scroll containers, opened beside the anchor on <paramref name="placement"/>'s
    /// side and flipped or shifted to stay in the window. Above/below popups are at least as wide as
    /// the anchor. Describe it only while it is open; add <c>OnDismiss</c> to have a press outside it,
    /// or Escape, close it.
    /// </summary>
    /// <example>
    /// <code>
    /// using (ui.Row().Pad(8).OnClick(Msg.Open))
    /// {
    ///     ui.Text(choices[selected]);
    ///     if (open)
    ///         using (ui.Popup().OnDismiss(Msg.Close))
    ///             for (int i = 0; i &lt; choices.Length; i++) ui.Text(choices[i]).Id(i).OnClick(new Msg(i));
    /// }
    /// </code>
    /// </example>
    private Element<TMsg> PopupCore(
        PopupPlacement placement = PopupPlacement.Below, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> element = BoxCore();
        ref ElementDesc<TMsg> desc = ref Items[element.Index];
        ref OverlayDesc overlay = ref Overlays.Of(ref desc.Overlay, ref desc.Parts);
        overlay.Shown = true;
        overlay.Placement = placement;
        overlay.MatchAnchorWidth = placement is PopupPlacement.Below or PopupPlacement.Above or PopupPlacement.BelowEnd
            or PopupPlacement.AboveEnd;
        desc.Layout.Absolute = true;
        desc.Layout.Clip = true;
        desc.Layout.Padding = Edges.All(4);
        desc.Paint.Fill = Theme.RaisedSurface;
        desc.Paint.BorderWidth = 1;
        desc.Paint.BorderColor = Theme.Border;
        desc.Paint.Radius = 8;
        return element;
    }

    /// <summary>
    /// A tooltip bubble below the element with visual id <paramref name="anchorVisualId"/>, centred under the
    /// pointer where it rested, <paramref name="pointer"/>, but starting no further left than the element; on a tall
    /// element, just below the pointer. <c>UiApp</c> adds it at the root after <c>Render</c> when a <c>Tooltip</c>
    /// is due.
    /// </summary>
    internal void TooltipBubble(string? text, ImageSource? image, float imageSize, int anchorVisualId, Vector2 pointer,
        KeyChord keys = default)
    {
        Element<TMsg> element = PopupCore(PopupPlacement.Below).Id(TooltipKey).MaxWidth(320).PadX(8).PadY(5).Radius(6)
            .Fill(Theme.Tooltip).Border(0, default);
        ref ElementDesc<TMsg> desc = ref Items[element.Index];
        ref OverlayDesc overlay = ref Overlays.Of(ref desc.Overlay, ref desc.Parts);
        overlay.AnchorVisual = anchorVisualId;
        overlay.MatchAnchorWidth = false;
        overlay.HasPointer = true;
        overlay.Pointer = pointer;
        Semantics.Of(ref desc.Semantics, ref desc.Parts).Role = Role.Tooltip;
        using (Open(element))
        {
            if (image != null)
            {
                TooltipPicture(image, imageSize, text != null);
            }

            // The keys of the element's Shortcut after what it does, as a desktop's tooltips name them.
            if (text != null && keys.IsNone)
            {
                Text(text).FontSize(Theme.FontSize - 1).TextColor(Theme.TooltipText).Wrap();
            }
            else if (text != null)
            {
                using (Open(BoxCore().Direction(Axis.Row).Gap(8).AlignItems(Align.Center)))
                {
                    Text(text).FontSize(Theme.FontSize - 1).TextColor(Theme.TooltipText).Wrap().Shrink();
                    ShortcutKeysOf(keys, Theme.TooltipText, Theme.TooltipText.WithAlpha(0.12f));
                }
            }
        }
    }

    internal const string TooltipKey = "cushtyui.tooltip";

    // A tooltip's picture, fitted in a square of `size` with its aspect kept (the square itself until it has loaded),
    // over the caption if there is one.
    private void TooltipPicture(ImageSource image, float size, bool captioned)
    {
        Vector2 natural = image.Size;
        float width = size;
        float height = size;
        if (natural.X > 0 && natural.Y > 0)
        {
            float scale = MathF.Min(size / natural.X, size / natural.Y);
            width = MathF.Round(natural.X * scale);
            height = MathF.Round(natural.Y * scale);
        }

        Element<TMsg> picture = ImageCore(image).Size(width, height).Fit(ImageFit.Contain).Radius(4)
            .Role(Role.Decoration);
        if (captioned)
        {
            picture.Margin(new Edges(Top: 3, Bottom: 4));
        }
        else
        {
            picture.Margin(new Edges(Top: 3, Bottom: 3));
        }
    }

    /// <summary>
    /// The mark where the middle button went down to scroll, <paramref name="origin"/>: a disc with arrows along the
    /// axes it scrolls, which the pointer goes through. <c>UiApp</c> adds it at the root after <c>Render</c> while the
    /// middle button scrolls.
    /// </summary>
    internal void MiddleScrollMark(Vector2 origin, ScrollMode axes)
    {
        const float Size = 32;
        VectorPath arrows = axes switch
        {
            ScrollMode.Vertical => MiddleScrollArrows.Vertical,
            ScrollMode.Horizontal => MiddleScrollArrows.Horizontal,
            _ => MiddleScrollArrows.Both,
        };
        Element<TMsg> element = PopupCore().Id(MiddleScrollKey).At(origin.X - (Size / 2), origin.Y - (Size / 2))
            .Size(Size, Size).Pad(4).Radius(Size / 2).Fill(Theme.RaisedSurface).Border(1, Theme.Border).HitTest(false);
        Semantics.Of(ref Items[element.Index].Semantics, ref Items[element.Index].Parts).Role = Role.Decoration;
        using (Open(element))
        {
            IconCore(arrows).Size(Size - 10, Size - 10).TextColor(Theme.Text).Role(Role.Decoration).HitTest(false);
        }
    }

    internal const string MiddleScrollKey = "cushtyui.middle-scroll";

    /// <summary>
    /// A keyboard shortcut with no element: <paramref name="message"/> is sent when the chord is pressed anywhere in
    /// the window, after element shortcuts. Bound for as long as it is described, like an element.
    /// </summary>
    public void Shortcut(int key, KeyModifiers modifiers, TMsg message)
    {
        if (ShortcutCount == Shortcuts.Length)
        {
            Array.Resize(ref Shortcuts, ShortcutCount * 2);
        }

        Shortcuts[ShortcutCount++] = new WindowShortcut<TMsg>
        {
            Chord = new KeyChord(key, modifiers),
            Message = message,
        };
    }

    /// <summary>
    /// A keyboard shortcut of one key with none held, <c>Shortcut(Keys.Delete, DeleteCommand)</c>, wherever the
    /// focus is in the window. A field being typed in takes its own keys first.
    /// </summary>
    public void Shortcut(int key, TMsg message) => Shortcut(key, KeyModifiers.None, message);

    /// <summary>
    /// The message of the first window shortcut (<see cref="Shortcut"/>) bound to this chord in the last pass (hosts).
    /// </summary>
    public bool TryShortcut(int key, KeyModifiers modifiers, out TMsg message)
    {
        for (int i = 0; i < ShortcutCount; i++)
        {
            if (!Shortcuts[i].Chord.Matches(key, modifiers))
            {
                continue;
            }

            message = Shortcuts[i].Message;
            return true;
        }

        message = default;
        return false;
    }
}
