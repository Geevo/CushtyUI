using CushtyUI.Text;

namespace CushtyUI;

internal static partial class ElementChecks
{
    private sealed partial class Walk
    {
        // Each text on screen in the order drawn, where its letters are, and each control that may lie over one.
        private readonly List<(int Id, int Order, RectF Letters)> _texts = [];
        private readonly List<(int Id, int Order, RectF Seen)> _controls = [];

        private void RememberForReading(in ElementInfo element, in Surroundings here)
        {
            int order = _texts.Count + _controls.Count;
            RectF seen = Intersect(here.Visible, element.Bounds);
            if (seen.Width <= 0 || seen.Height <= 0)
            {
                return;
            }

            if (IsTarget(in element))
            {
                _controls.Add((element.Id, order, seen));
            }
            else if (element.Text is { Length: > 0 } && element.TextWidth > 0 && element.Paint.TextColor.A > 0
                && !IsEditor(element.Role))
            {
                RectF letters = Intersect(here.Visible, Letters(in element));
                if (letters.Width > 0 && letters.Height > 0)
                {
                    _texts.Add((element.Id, order, letters));
                }
            }
        }

        // A word broken inside itself reads as two: its box is wide enough for the text to wrap, so it fits, but not
        // for that word.
        private void CheckWordsWhole(in ElementInfo element)
        {
            if (tree.InspectSplitWord(element.Id) is not { } word)
            {
                return;
            }

            problems.Add(Problem(
                tree,
                element,
                "split-word",
                $"cuts a word in two at the end of a line, \"{word.Before}\" and \"{word.After}\".",
                "give it room for its longest word: a MinWidth(), less padding or less beside it at this size."));
        }

        /// <summary>
        /// Finds text a control drawn after it lies over: both are laid out as asked, so nothing else sees it.
        /// </summary>
        public void HiddenText()
        {
            foreach ((int text, int textOrder, RectF letters) in _texts)
            {
                foreach ((int control, int controlOrder, RectF seen) in _controls)
                {
                    if (controlOrder < textOrder || !Hides(seen, letters) || !Covers(control, text, letters))
                    {
                        continue;
                    }

                    if (tree.TryInspect(text, out ElementInfo hidden) && tree.TryInspect(control, out ElementInfo over))
                    {
                        problems.Add(Problem(
                            tree,
                            hidden,
                            "hidden-text",
                            $"is under {ElementInspection.Describe(in over)}{At(over)}, which hides some of it.",
                            "give each its own room: both in a Row() or Column(), or a larger box for the two."));
                    }

                    break;
                }
            }
        }

        // What scrolls under a button floating over it can be scrolled out again, a popup is meant to lie over the
        // page, and a control shown as its row is pointed at isn't there to read past.
        private bool Covers(int control, int text, RectF letters) =>
            !Inside(text, control)
            && PopupOf(control) == PopupOf(text)
            && ScrollerOf(text) == ScrollerOf(control)
            && !ShownOnHover(control)
            && !ShownOnHover(text)
            && DrawsOver(control, letters);

        // Whether the control, or something in it, draws where the letters are: one with no fill of its own (an icon to
        // press) hides only what its icon lies on.
        private bool DrawsOver(int id, RectF letters)
        {
            if (!tree.TryInspect(id, out ElementInfo element)
                || element.Paint.Opacity <= 0.01f
                || (element.Flags & ElementFlags.Popup) != 0)
            {
                return false;
            }

            PaintStyle paint = element.Paint;
            bool fills = paint.Fill.A > 0.1f || paint.Gradient != GradientKind.None && !paint.Gradient.IsRing();
            bool draws = fills || (element.Flags & ElementFlags.Icon) != 0 || element.Kind == "Image";
            if (draws && Hides(element.Bounds, letters))
            {
                return true;
            }

            if (element.Text is { Length: > 0 } && Hides(Letters(in element), letters))
            {
                return true;
            }

            for (int child = tree.InspectFirstChild(id); child >= 0; child = tree.InspectNextSibling(child))
            {
                if (DrawsOver(child, letters))
                {
                    return true;
                }
            }

            return false;
        }

        // Enough to make a letter hard to read, not two edges that meet.
        private static bool Hides(RectF over, RectF letters)
        {
            RectF shared = Intersect(over, letters);
            return shared.Width >= 3 && shared.Height >= 3;
        }

        private int ScrollerOf(int id)
        {
            for (int node = id; node >= 0 && tree.TryInspect(node, out ElementInfo element); node = element.Parent)
            {
                if ((element.Flags & ElementFlags.Scrolls) != 0)
                {
                    return node;
                }
            }

            return -1;
        }

        // Where a text's letters are in its box: as wide as its widest line, at the side it is aligned to, without the
        // room its lines keep above and under the letters.
        private static RectF Letters(in ElementInfo element)
        {
            float scale = DrawnScale(in element);
            Edges padding = element.Layout.Padding;
            float left = element.Bounds.X + (padding.Start * scale);
            float inner = element.Bounds.Right - (padding.End * scale) - left;
            // One ending in … is measured whole but drawn no wider than its box.
            bool ellipsis = (element.Flags & ElementFlags.Ellipsis) != 0;
            float whole = element.TextWidth * scale;
            float width = ellipsis ? MathF.Min(whole, inner) : whole;
            float room = inner - width;
            float shift = element.TextAlign switch
            {
                TextAlign.End => MathF.Max(0, room),
                TextAlign.Center => MathF.Max(0, room / 2),
                _ => 0,
            };
            float lead = MathF.Max(0, MathF.Min(element.TextHeight, element.FontSize * 1.6f) - element.FontSize) / 2;
            return new RectF(
                left + shift,
                element.Bounds.Y + ((padding.Top + lead) * scale),
                width,
                (element.TextHeight - (lead * 2)) * scale);
        }
    }
}
