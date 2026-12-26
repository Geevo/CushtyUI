using System.Globalization;
using System.Numerics;

namespace CushtyUI.Hosting;

/// <summary>
/// What an edit changed on a page, by the page before and after it: what appeared, went, says something else or looks
/// otherwise, each with the line that makes it. What only moved, as the rest did round it, is counted.
/// </summary>
internal sealed class PageChanges
{
    private const int MostShown = 12;
    // Children compared each with each; a longer list is taken in order.
    private const int MostPairs = 40_000;

    private readonly record struct Change(string What, string Said, PageElement Element);

    private readonly List<Change> _changes = [];
    private readonly List<PageElement> _went = [];
    private readonly List<PageElement> _came = [];
    private readonly RectF _window;
    private int _moved;

    public PageChanges(PageElement before, PageElement after)
    {
        _window = after.Info.Bounds;
        Compare(before, after, control: after, said: false);
        TellComings(after);
    }

    /// <summary>The box round what changed, in the window's logical px; empty when none of it is in view.</summary>
    public RectF Box { get; private set; }

    /// <summary>Writes a line for each change, those from one line of the source together.</summary>
    public void Write(TextWriter output)
    {
        int shown = 0;
        int left = 0;
        foreach (IGrouping<(string, string), Change> alike in _changes.GroupBy(
            change => (change.What, Source(change.Element))))
        {
            int count = alike.Count();
            if (shown == MostShown)
            {
                left += count;
                continue;
            }

            shown++;
            string more = count > 1 ? $" (and {count - 1} more from that line)" : "";
            string source = Source(alike.First().Element);
            output.WriteLine($"  {alike.First().Said}{(source.Length > 0 ? " · " : "")}{source}{more}");
        }

        if (_changes.Count == 0 && _moved == 0)
        {
            output.WriteLine("  no element on this page changed");
        }

        if (left > 0)
        {
            output.WriteLine($"  and {left} more");
        }

        if (_moved > 0)
        {
            output.WriteLine($"  {_moved} {(_changes.Count > 0 ? "more " : "")}moved or resized only");
        }
    }

    private void Compare(PageElement before, PageElement after, PageElement control, bool said)
    {
        // A control's own parts have no line of their own: their change is the control's, told once.
        bool isPart = after.Info.SourceFile == null;
        control = isPart ? control : after;
        said &= isPart;
        List<string> differences = Differences(before.Info, after.Info);
        if (differences.Count > 0 && !said)
        {
            said = true;
            string what = string.Join(", ", differences);
            string words = Words(before.Info, after.Info);
            PageElement at = isPart ? control : after;
            Add(words.Length > 0 ? "words" : what, Named(before.Info, at.Info, isPart, words, what), at);
        }
        else if (differences.Count == 0 && !Near(before.Info.Bounds, after.Info.Bounds))
        {
            _moved++;
        }

        foreach ((PageElement? was, PageElement? now) in Pairs(before.Children, after.Children))
        {
            if (was != null && now != null)
            {
                Compare(was, now, control, said);
            }
            else if (now != null && (now.Info.SourceFile != null || !said))
            {
                _came.Add(now);
            }
            else if (was != null && (was.Info.SourceFile != null || !said))
            {
                _went.Add(was);
                Include(after.Info.Bounds);
            }
        }
    }

    private void TellComings(PageElement root)
    {
        foreach (PageElement now in _came)
        {
            int moved = _went.FindIndex(was => was.Content == now.Content);
            if (moved >= 0)
            {
                _went.RemoveAt(moved);
            }

            Add(moved >= 0 ? "elsewhere" : "new", (moved >= 0 ? "moved " : "new ") + Whole(now) + At(now), now);
        }

        foreach (PageElement was in _went)
        {
            _changes.Add(new Change("gone", "gone " + Whole(was), was));
        }

        // Only something gone leaves no better place to look at than where it was.
        if (Box.IsEmpty && _went.Count > 0)
        {
            Include(root.Info.Bounds);
        }
    }

    private void Add(string what, string said, PageElement element)
    {
        _changes.Add(new Change(what, said, element));
        Include(element.Info.Bounds);
    }

    private void Include(RectF bounds)
    {
        RectF seen = bounds.Intersect(_window);
        if (!seen.IsEmpty)
        {
            Box = Box.IsEmpty ? seen : Box.Union(seen);
        }
    }

    // The children before and after, each with its other self where it has one, in order: the pairing whose pairs are
    // most alike in all.
    private static List<(PageElement? Was, PageElement? Now)> Pairs(List<PageElement> before, List<PageElement> after)
    {
        var pairs = new List<(PageElement?, PageElement?)>();
        int start = 0;
        int shorter = Math.Min(before.Count, after.Count);
        while (start < shorter && before[start].Content == after[start].Content)
        {
            pairs.Add((before[start], after[start]));
            start++;
        }

        int same = 0; // at the end
        while (same < shorter - start && before[^(same + 1)].Content == after[^(same + 1)].Content)
        {
            same++;
        }

        int beforeCount = before.Count - start - same;
        int afterCount = after.Count - start - same;
        List<PageElement> beforeRest = before.GetRange(start, beforeCount);
        List<PageElement> afterRest = after.GetRange(start, afterCount);
        if ((long)beforeCount * afterCount > MostPairs)
        {
            for (int i = 0; i < Math.Max(beforeCount, afterCount); i++)
            {
                pairs.Add((beforeRest.ElementAtOrDefault(i), afterRest.ElementAtOrDefault(i)));
            }
        }
        else
        {
            AddAlike(beforeRest, afterRest, pairs);
        }

        for (int i = same; i > 0; i--)
        {
            pairs.Add((before[^i], after[^i]));
        }

        return pairs;
    }

    private static void AddAlike(
        List<PageElement> before, List<PageElement> after, List<(PageElement?, PageElement?)> pairs)
    {
        // best[i, j]: how alike the best pairing of what's left from i and j on is.
        float[,] best = new float[before.Count + 1, after.Count + 1];
        float[,] likeness = new float[before.Count, after.Count];
        for (int i = before.Count - 1; i >= 0; i--)
        {
            for (int j = after.Count - 1; j >= 0; j--)
            {
                likeness[i, j] = before[i].Likeness(after[j]);
                float paired = likeness[i, j] > 0 ? likeness[i, j] + best[i + 1, j + 1] : 0;
                best[i, j] = Math.Max(paired, Math.Max(best[i + 1, j], best[i, j + 1]));
            }
        }

        int was = 0;
        int now = 0;
        while (was < before.Count || now < after.Count)
        {
            bool both = was < before.Count && now < after.Count;
            if (both && likeness[was, now] > 0
                && best[was, now] <= likeness[was, now] + best[was + 1, now + 1])
            {
                pairs.Add((before[was++], after[now++]));
            }
            else if (now == after.Count || (both && best[was + 1, now] >= best[was, now + 1]))
            {
                pairs.Add((before[was++], null));
            }
            else
            {
                pairs.Add((null, after[now++]));
            }
        }
    }

    private static List<string> Differences(in ElementInfo before, in ElementInfo after)
    {
        var said = new List<string>();
        if (before.Text != after.Text || before.Label != after.Label)
        {
            said.Add("words");
        }

        LayoutStyle was = before.Layout;
        LayoutStyle now = after.Layout;
        AddIf(said, "gap", was.Gap, now.Gap);
        if (was.RowGap != was.Gap || now.RowGap != now.Gap) // Gap(12) sets both
        {
            AddIf(said, "row gap", was.RowGap, now.RowGap);
        }

        AddIf(said, "padding", Sides(was.Padding), Sides(now.Padding));
        AddIf(said, "margin", Sides(was.Margin), Sides(now.Margin));
        AddIf(said, "width", Size(was.Width), Size(now.Width));
        AddIf(said, "height", Size(was.Height), Size(now.Height));
        AddIf(said, "grow", was.Grow, now.Grow);
        AddIf(said, "direction", $"{was.Direction}", $"{now.Direction}");
        AddIf(said, "items", $"{was.AlignItems}", $"{now.AlignItems}");
        AddIf(said, "justify", $"{was.Justify}", $"{now.Justify}");
        AddIf(said, "text size", before.FontSize, after.FontSize);
        if (said.Count == 0 && was != now)
        {
            said.Add("layout");
        }

        AddLook(said, before, after);
        if (before.Tooltip != after.Tooltip)
        {
            said.Add("tooltip");
        }

        if (before.Role != after.Role)
        {
            said.Add($"role {before.Role} → {after.Role}");
        }

        if (before.Shortcut != after.Shortcut)
        {
            said.Add("shortcut");
        }

        const ElementFlags Told = ElementFlags.Clickable | ElementFlags.Disabled | ElementFlags.Draggable;
        ElementFlags turned = (before.Flags ^ after.Flags) & Told;
        if (turned != 0)
        {
            said.Add($"{(after.Flags & turned) switch
            {
                0 => "no longer ",
                _ => "now ",
            }}{turned.ToString().ToLowerInvariant()}");
        }

        return said;
    }

    private static void AddLook(List<string> said, in ElementInfo before, in ElementInfo after)
    {
        PaintStyle was = before.Paint;
        PaintStyle now = after.Paint;
        int known = said.Count;
        AddIf(said, "radius", was.Radius, now.Radius);
        AddIf(said, "opacity", was.Opacity, now.Opacity);
        AddIf(said, "border", was.BorderWidth, now.BorderWidth);
        AddIf(said, "fill", was.Fill, now.Fill);
        AddNamed(said, "gradient", was.Gradient != now.Gradient || before.Extras.GradientTo != after.Extras.GradientTo);
        if (now.BorderWidth > 0)
        {
            AddIf(said, "border colour", was.BorderColor, now.BorderColor);
        }

        if (after.Text != null || after.Icon != 0)
        {
            AddIf(said, "text colour", was.TextColor, now.TextColor);
        }

        AddNamed(said, "shape", before.Icon != after.Icon);
        AddNamed(said, "shadow", was.HasShadow != now.HasShadow);
        // A text's colour goes down to what's in the element, which tells it.
        PaintStyle told = was with { TextColor = now.TextColor, BorderColor = now.BorderColor };
        if (said.Count == known && (told != now || before.Extras != after.Extras))
        {
            said.Add("look");
        }
    }

    private static void AddIf(List<string> said, string name, float was, float now)
    {
        if (was != now)
        {
            said.Add(string.Create(CultureInfo.InvariantCulture, $"{name} {was:0.##} → {now:0.##}"));
        }
    }

    private static void AddIf(List<string> said, string name, string was, string now)
    {
        if (was != now)
        {
            said.Add($"{name} {was} → {now}");
        }
    }

    private static void AddIf(List<string> said, string name, ColorF was, ColorF now)
    {
        if (was != now)
        {
            said.Add($"{name} {Hex(was)} → {Hex(now)}");
        }
    }

    private static void AddNamed(List<string> said, string name, bool changed)
    {
        if (changed)
        {
            said.Add(name);
        }
    }

    private static string Sides(Edges edges)
    {
        if (edges.Start == edges.End && edges.Top == edges.Bottom && edges.Start == edges.Top)
        {
            return edges.Top.ToString("0.##", CultureInfo.InvariantCulture);
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{edges.Start:0.##},{edges.Top:0.##},{edges.End:0.##},{edges.Bottom:0.##}");
    }

    private static string Hex(ColorF colour)
    {
        if (colour.A <= 0)
        {
            return "none";
        }

        string alpha = colour.A < 1 ? $"{Byte(colour.A):X2}" : "";
        return $"#{Byte(colour.R):X2}{Byte(colour.G):X2}{Byte(colour.B):X2}{alpha}";

        static int Byte(float part) => (int)MathF.Round(Math.Clamp(part, 0, 1) * 255);
    }

    private static string Size(Length length) => length.Kind == SizeKind.Fixed
        ? length.Value.ToString("0.##", CultureInfo.InvariantCulture)
        : $"{length.Kind}".ToLowerInvariant();

    private static string Words(in ElementInfo before, in ElementInfo after)
    {
        if (before.Text != after.Text)
        {
            return $"{Quoted(before.Text)} → {Quoted(after.Text)}";
        }

        return before.Label != after.Label ? $"label {Quoted(before.Label)} → {Quoted(after.Label)}" : "";
    }

    private static string Named(in ElementInfo before, in ElementInfo at, bool isPart, string words, string what)
    {
        string bounds = At(at.Bounds);
        if (words.Length == 0 || isPart)
        {
            string change = words.Length > 0 ? words : what;
            return $"{ElementInspection.Describe(at)} {change}{bounds}";
        }

        string rest = what.StartsWith("words, ", StringComparison.Ordinal) ? what["words".Length..] : "";
        return $"{before.Kind} {words}{rest}{bounds}";
    }

    private static string Quoted(string? text)
    {
        string line = (text ?? "").ReplaceLineEndings(" ");
        return line.Length > 60 ? $"\"{line[..60]}…\"" : $"\"{line}\"";
    }

    private static string Whole(PageElement element)
    {
        string said = ElementInspection.Describe(element.Info);
        bool named = element.Info.Text is { Length: > 0 } || element.Info.Label is { Length: > 0 };
        if (!named && element.Words.Count > 0)
        {
            said += " with " + string.Join(", ", element.Words.Take(3).Select(Quoted));
        }

        return said;
    }

    private static string At(PageElement element) => At(element.Info.Bounds);

    private static string At(RectF bounds) => string.Create(
        CultureInfo.InvariantCulture,
        $" [{bounds.X:0.#},{bounds.Y:0.#} {bounds.Width:0.#}x{bounds.Height:0.#}]");

    private static string Source(PageElement element) => element.Info.SourceShort is { } file
        ? $"{file}:{element.Info.SourceLine}"
        : "";

    // Half a pixel is a rounding, not a move.
    private static bool Near(RectF one, RectF other)
    {
        var apart = Vector4.Abs(
            new Vector4(one.X, one.Y, one.Width, one.Height)
                - new Vector4(other.X, other.Y, other.Width, other.Height));
        return Math.Max(Math.Max(apart.X, apart.Y), Math.Max(apart.Z, apart.W)) <= 0.5f;
    }
}
