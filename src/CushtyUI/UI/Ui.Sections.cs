namespace CushtyUI;

// A long column drawn near the view: of its rows, the open container describes those the tree says are near what its
// scroller shows, and padding stands for the rest, as tall as they were laid out (ElementTree.Sections).
public sealed partial class Ui<TMsg>
{
    private long[] _sectionKeys = new long[64];
    private int _sectionKeyCount;

    // Each section's row keys this pass, one after another: SectionStart and SectionCount on its description.
    internal long[] SectionKeyArray => _sectionKeys;

    // Which of the open container's rows, known in order by keys (what their heights are kept by), to describe: in its
    // using, before anything else, each row one element, in order.
    internal VirtualWindow RowsNearView(int index, ReadOnlySpan<long> keys)
    {
        if (_depth <= 1 || _stack[_depth - 1] != index || Items[index].ChildCount > 0)
        {
            throw new InvalidOperationException(
                "RowsNearView is for a container open as it's made: ask inside its using, before anything goes in it.");
        }

        ref ElementDesc<TMsg> desc = ref Items[index];
        // Known by where it's asked from and its first row: an id chained on the container after this (as a control's
        // id: is) isn't on it yet, and a loop's sections differ in their rows.
        ref SectionDesc section = ref Sections.Of(ref desc.Section, ref desc.Parts);
        section.Path = ElementPath.Mix(OpenPath(), keys.IsEmpty ? 0 : keys[0]);
        if (_sectionKeyCount + keys.Length > _sectionKeys.Length)
        {
            Array.Resize(ref _sectionKeys, Math.Max(_sectionKeyCount + keys.Length, _sectionKeys.Length * 2));
        }

        keys.CopyTo(_sectionKeys.AsSpan(_sectionKeyCount));
        section.Start = _sectionKeyCount;
        section.Count = keys.Length;
        _sectionKeyCount += keys.Length;
        if (Windows == null)
        {
            section.First = 0;
            section.End = keys.Length;
            return new VirtualWindow(0, keys.Length);
        }

        VirtualWindow window = Windows.SectionRows(section.Path, keys, desc.Layout.Gap, _height, out float above,
            out float below);
        section.First = window.First;
        section.End = window.End;
        section.Above = above;
        Edges padding = desc.Layout.Padding;
        desc.Layout.Padding = padding with { Top = padding.Top + above, Bottom = padding.Bottom + below };
        return window;
    }
}
