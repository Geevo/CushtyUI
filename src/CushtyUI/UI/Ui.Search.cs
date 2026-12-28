namespace CushtyUI;

// A view described off screen for a SearchIndex: what each element says, and where it is.
public sealed partial class Ui<TMsg>
{
    // Described for an index, not for a window: what would reach outside it (a web view's engine) isn't started.
    internal bool Offscreen;

    private long[] _gatherPath = new long[32];

    // Adds the words of what this pass described to the index, as the view it holds, under group.
    internal void Gather(SearchIndex into, int group) => Gather(into, group, 0, 0, -1, Role.None);

    // The children of parent at depth (their keys go at _gatherPath[depth]); control is the depth of the named control
    // they are in, whose role is controlRole, or -1.
    private void Gather(SearchIndex into, int group, int parent, int depth, int control, Role controlRole)
    {
        if (depth == _gatherPath.Length)
        {
            Array.Resize(ref _gatherPath, depth * 2);
        }

        for (int child = Items[parent].FirstChild; child >= 0; child = Items[child].NextSibling)
        {
            ref ElementDesc<TMsg> desc = ref Items[child];
            ref readonly SemanticsDesc semantics = ref Semantics[desc.Semantics];
            if (desc.Inert || semantics.Role == Role.Decoration || Overlays[desc.Overlay].Shown)
            {
                continue;
            }

            _gatherPath[depth] = IdentityOf(child, parent);
            Role role = RoleOf(in desc, semantics.Role);
            bool heading = role == Role.Heading;
            ReadOnlySpan<char> label = semantics.Label != null
                ? semantics.Label
                : Chars.AsSpan(semantics.LabelStart, semantics.LabelLength);
            if (!label.IsWhiteSpace())
            {
                SearchRank rank = heading ? SearchRank.Title : SearchRank.Name;
                into.Add(group, label.Trim().ToString(), role, rank, Locator(control >= 0 ? control : depth));
            }

            if (desc.HasText && Fields[desc.Field].Editor == null)
            {
                ReadOnlySpan<char> text = Chars.AsSpan(desc.TextStart, desc.TextLength).Trim();
                if (!text.IsWhiteSpace())
                {
                    SearchRank rank = (heading, control >= 0) switch
                    {
                        (true, _) => SearchRank.Title,
                        (_, true) => SearchRank.Name,
                        _ => SearchRank.Text,
                    };
                    Role said = control >= 0 ? controlRole : OwnRole(role);
                    into.Add(group, text.ToString(), said, rank, Locator(control >= 0 ? control : depth));
                }
            }

            bool named = control < 0 && IsNamedControl(role);
            Gather(into, group, child, depth + 1, named ? depth : control, named ? role : controlRole);
        }
    }

    // What the element is, as the tree works it out where it was given no role: a field, a slider, a button.
    private Role RoleOf(in ElementDesc<TMsg> desc, Role given)
    {
        if (given != Role.None)
        {
            return given;
        }

        if (Fields[desc.Field].Editor != null)
        {
            return Role.TextField;
        }

        if (Inputs[desc.Input].Step != null)
        {
            return Role.Slider;
        }

        return Handlers[desc.Handlers].HasClick ? Role.Button : Role.None;
    }

    private static Role OwnRole(Role role) => role == Role.None ? Role.Text : role;

    private ElementLocator Locator(int depth) => new(_gatherPath.AsSpan(0, depth + 1).ToArray());

    // A control whose words, its own and those inside it, are its name: what a search finds is the control.
    private static bool IsNamedControl(Role role) => role is Role.Button or Role.Checkbox or Role.Switch or Role.Slider
        or Role.TextField or Role.Link or Role.RadioButton or Role.Tab or Role.Option or Role.ComboBox
        or Role.MenuItem or Role.CheckMenuItem or Role.RadioMenuItem or Role.ListItem or Role.TreeItem
        or Role.SpinButton;
}
