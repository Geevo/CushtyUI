using GpuCs.Platform;
using System.Globalization;
using System.Text;

namespace GpuCs.UI;

/// <summary>
/// What an element is, for accessibility and for tools that find elements by role and name. Most elements
/// get theirs from how they were built (a <c>Checkbox</c> is a checkbox, a clickable box is a button, a
/// <c>Virtualize</c> list is a list); <c>Role(...)</c> overrides it.
/// </summary>
public enum Role : byte
{
    /// <summary>Not set: worked out from the element (see <see cref="Role"/>).</summary>
    None,
    /// <summary>A plain container. Left out of the semantic tree unless it has a label; its children are kept.</summary>
    Group,
    /// <summary>Drawn but not meaningful (a check mark, an icon next to a label): left out with its subtree.</summary>
    Decoration,
    Window,
    Text,
    Button,
    Checkbox,
    Switch,
    Slider,
    TextField,
    List,
    ScrollView,
    Popup,
    Menu,
    MenuItem,
    Tooltip,
    /// <summary>An <c>Image</c>. Named by its <c>Label</c>; one that says nothing should be a <see cref="Decoration"/>.</summary>
    Image,
    /// <summary>A <c>Span</c> with <c>OnClick</c>: an inline link, a child of its paragraph's text.</summary>
    Link,
    /// <summary>A <c>Radio</c>: checked when it is the group's selected option.</summary>
    RadioButton,
    /// <summary>A <c>RadioGroup</c>, named by its <c>Label</c>.</summary>
    RadioGroup,
    /// <summary>A <c>Select</c>: its value is the selected option's text; expanded while its list is open.</summary>
    ComboBox,
    /// <summary>The list a <c>Select</c> opens.</summary>
    ListBox,
    /// <summary>An option in a <see cref="ListBox"/>; selected when it is the select's value.</summary>
    Option,
    /// <summary>A <c>Tabs</c> row.</summary>
    TabList,
    /// <summary>A <c>Tab</c>; selected when it is the shown one.</summary>
    Tab,
    /// <summary>The content a tab shows (<c>TabPanel</c>).</summary>
    TabPanel,
    /// <summary>A <c>Progress</c> bar or <c>Spinner</c>: value 0..1, or busy when indeterminate.</summary>
    ProgressBar,
    /// <summary>A <c>MenuBar</c>: a row of menu titles.</summary>
    MenuBar,
    /// <summary>A <c>MenuCheck</c>: a menu item that is checked or not.</summary>
    CheckMenuItem,
    /// <summary>A <c>Dialog</c>, named by its title.</summary>
    Dialog,
    /// <summary>A dialog that tells or asks (<c>MessageBox</c>, <c>Confirm</c>).</summary>
    Alert,
    /// <summary>A <c>Split</c>'s divider: its value is the first pane's size, between a minimum and a maximum.</summary>
    Separator,
    /// <summary>A <c>TreeView</c>.</summary>
    Tree,
    /// <summary>A row of a <c>TreeView</c>, with a level; expanded or collapsed when it has children.</summary>
    TreeItem,
    /// <summary>A <c>Table</c>.</summary>
    Table,
    /// <summary>A row of a <c>Table</c> (or its header row); selected when the app's selection holds it.</summary>
    TableRow,
    /// <summary>A cell of a <see cref="TableRow"/>.</summary>
    TableCell,
    /// <summary>A column's title in a <c>Table</c>'s header.</summary>
    ColumnHeader,
    /// <summary>A <c>NumberField</c>: an editable number with a value, a minimum and a maximum.</summary>
    SpinButton,
    /// <summary>A <c>PasswordField</c> while its text is hidden: its value reads as dots.</summary>
    PasswordText,
    /// <summary>A toast (<c>Toasts</c>): announced when it appears, without taking the focus.</summary>
    Notification,
    /// <summary>A <c>Banner</c> that informs: announced politely when it appears.</summary>
    Status,
    /// <summary>An item of a <see cref="List"/> that is neither an option nor a row: a chip in a <c>ChipField</c>.</summary>
    ListItem,
    /// <summary>A heading over a part of the window: a list's title, a dialog's section. Screen readers jump between them.</summary>
    Heading,
    /// <summary>A row of buttons that act on something (a list's selection, an editor's text).</summary>
    ToolBar,
}

/// <summary>Which part of a <c>Select</c> an element is.</summary>
internal enum SelectPart : byte { None, Button, List, Option }

/// <summary>A container whose items are one Tab stop, moved between with the arrow keys.</summary>
internal enum Roving : byte { None, Radio, Tabs, Segments, List, Grid, Options }

/// <summary>Which part of a splitter, tree or table an element is.</summary>
internal enum ControlPart : byte
{
    None, Split, Divider, Tree, TreeRow, TreeChevron, Table, TableBody, Header, ColumnEdge, TableRow, TableHeader,
    // Fields: the box around a number or password field, the text inside one (or a picker's hex field),
    // a number field's steppers, a password's reveal button, a date or colour field's button, its popup, the calendar's
    // grid, a day, the month buttons, and the colour picker's saturation and brightness square.
    NumberField, PasswordBox, FieldText, StepUp, StepDown, Reveal, DateField, ColorField, FieldPopup,
    CalGrid, CalDay, CalPrev, CalNext, ColorPad,
    // an expander (its header button and its body), a toast stack and a toast, a combo box (its text and
    // list), a chip field and a chip (its remove button).
    Expander, ExpanderHeader, ExpanderBody, Accordion, Banner, BannerClose, Toasts, Toast, ToastAction, ToastClose, Combo, ComboList, ComboOption, ChipField, Chip, ChipRemove,
    // a rich-text editor and the paragraph of one of its blocks (OptionIndex holds the block).
    RichText, RichBlock,
    // A labelled field: its label, the app's control, and an error or hint under it.
    Field,
}

/// <summary>Which part of a menu bar or menu an element is.</summary>
internal enum MenuPart : byte { None, Bar, Title, Menu, Item, Sub }

[Flags]
public enum SemanticState : uint
{
    None = 0,
    /// <summary>Keyboard focus is on it.</summary>
    Focused = 1,
    /// <summary>Tab can reach it (clickable, a text field or a slider).</summary>
    Focusable = 2,
    /// <summary>A checkbox that is checked or a switch that is on.</summary>
    Checked = 4,
    Hovered = 8,
    Pressed = 16,
    /// <summary>Some of it is on screen: presented, inside its clips, and not under opacity 0.</summary>
    Visible = 32,
    /// <summary>A text field showing its placeholder (its value is empty).</summary>
    Placeholder = 64,
    /// <summary>Turned off with <c>Disabled()</c> (its own or an ancestor's): takes no input, not focusable.</summary>
    Disabled = 128,
    /// <summary>An image still loading.</summary>
    Busy = 256,
    /// <summary>An image that failed to load (nothing is drawn), or a field whose value is wrong (<c>Error</c>, <c>Field</c>).</summary>
    Invalid = 512,
    /// <summary>Has a context menu (<c>OnContextMenu</c>): right click, the Menu key or Shift+F10 opens it.</summary>
    ContextMenu = 1024,
    /// <summary>Can be dragged (<c>Draggable</c>).</summary>
    Draggable = 2048,
    /// <summary>Takes drops (<c>OnDrop</c> or <c>OnFileDrop</c>).</summary>
    DropTarget = 4096,
    /// <summary>Text inside a <c>Selectable()</c> element: it can be selected and copied.</summary>
    SelectableText = 8192,
    /// <summary>The selected tab, or the option that is a select's value.</summary>
    Selected = 16384,
    /// <summary>A select whose list is open, or a menu title or submenu item whose menu is.</summary>
    Expanded = 32768,
    /// <summary>Opens a menu or list: a select, a menu title or a submenu item.</summary>
    Expandable = 65536,
    /// <summary>The button Enter presses in its dialog.</summary>
    Default = 131072,
    /// <summary>A checkbox that is partly checked (<c>Checked(null)</c>).</summary>
    Mixed = 262144,
    /// <summary>The open dialog that holds the keyboard and pointer: what's outside it can't be reached until it shuts.</summary>
    Modal = 524288,
}

/// <summary>One element of the semantic tree: what it is, what it is called, its state and where it is on screen.</summary>
/// <param name="VisualId">The element's visual id (stable while the element lives).</param>
/// <param name="Parent">Index of the parent in the list, or -1 for the window.</param>
/// <param name="Depth">Depth in the semantic tree (the window is 0).</param>
/// <param name="Name">The label, the text, or for a text field the placeholder; "" if none.</param>
/// <param name="Value">A slider's value or a text field's text; null for other roles.</param>
/// <param name="Bounds">Presented rect in logical px (after scrolling and motion), clipped to what is visible.</param>
/// <param name="Opacity">Where its opacity is heading, ancestors included (what hit testing goes by).</param>
/// <param name="Key">The element's integer key, if it was given one.</param>
/// <param name="Min">A slider's minimum.</param>
/// <param name="Max">A slider's maximum.</param>
/// <param name="Step">A slider's key step.</param>
/// <param name="Caret">A text field's caret (UTF-16 index into <see cref="Value"/>), or -1.</param>
/// <param name="Anchor">A text field's selection anchor (the selection runs between it and the caret), or -1.</param>
public sealed record SemanticNode(
    int VisualId, int Parent, int Depth, Role Role, string Name, string? Value, SemanticState State,
    RectF Bounds, float Opacity, int? Key, float Min = 0, float Max = 0, float Step = 0, int Caret = -1, int Anchor = -1)
{
    public bool Is(SemanticState state) => (State & state) == state;

    /// <summary>What a screen reader says after the name: <c>Description()</c>, a <c>DescribedBy()</c> element's text, or a tooltip.</summary>
    public string Description { get; init; } = "";

    /// <summary>Visual id of the element whose text names this one (<c>LabelledBy()</c>), or 0.</summary>
    public int LabelledBy { get; init; }

    /// <summary>Visual id of the element whose text describes this one (<c>DescribedBy()</c>), or 0.</summary>
    public int DescribedBy { get; init; }

    /// <summary>A link's characters in its paragraph's text (its parent's name): UTF-16 start, or -1 when not a link.</summary>
    public int LinkStart { get; init; } = -1;

    /// <summary>A link's end (exclusive) in its paragraph's text.</summary>
    public int LinkEnd { get; init; } = -1;

    /// <summary>Text that holds several lines (a rich-text editor); a text field otherwise holds one.</summary>
    public bool MultiLine { get; init; }

    /// <summary>A rich-text editor's formatted runs in <see cref="Value"/>, in order; text between them is plain. Null elsewhere.</summary>
    public IReadOnlyList<TextAttributeRun>? TextRuns { get; init; }

    /// <summary>A rich-text link's address; null for anything else.</summary>
    public string? Uri { get; init; }

    /// <summary>A tree item's level, 1 at the top; 0 for anything else.</summary>
    public int Level { get; init; }

    /// <summary>The value as a number when <see cref="Value"/> is words (<c>ValueText</c>); NaN otherwise.</summary>
    public double Number { get; init; } = double.NaN;

    /// <summary>The keyboard shortcut that does what activating it does (<c>Shortcut()</c>), or none.</summary>
    public KeyChord Shortcut { get; init; }

    /// <summary>A control that a screen reader can't name: it needs text, a <c>Label()</c> or a <c>LabelledBy()</c>.</summary>
    public bool Unnamed => Name.Length == 0 && Semantics.NeedsName(Role);

    /// <summary>One line: role, quoted name, value, states, key, id and bounds.</summary>
    public override string ToString()
    {
        var sb = new StringBuilder();
        Semantics.AppendLine(sb, this, indent: false);
        return sb.ToString();
    }
}

/// <summary>Something that can describe its elements as a semantic tree (an <see cref="ElementTree{TMsg}"/>).</summary>
public interface ISemanticTree
{
    /// <summary>The semantic tree in pre-order, window first. Allocates: for tools, tests and accessibility, not per frame.</summary>
    IReadOnlyList<SemanticNode> GetSemantics();

    /// <summary>Visual id of the keyboard-focused element, or -1.</summary>
    int FocusedVisualId { get; }

    /// <summary>
    /// Changes whenever the tree may describe itself differently: a render, a focus move, a caret or
    /// selection move. Presented bounds can move (scrolling, motion) without it changing.
    /// </summary>
    long SemanticVersion { get; }
}

/// <summary>
/// Where an app with several windows has them, for accessibility: each window is a root of the semantic tree
/// (a node with no parent), named by its visual id.
/// </summary>
public interface IWindowFrames
{
    /// <summary>Visual id of the window with keyboard focus, or -1 if none has it.</summary>
    int ActiveFrame { get; }

    /// <summary>Where the window's top-left is on screen (logical px); (0, 0) if unknown (Wayland).</summary>
    (int X, int Y) FrameOrigin(int frameVisualId);
}

/// <summary>
/// What an assistive technology (a screen reader, a test driver) can do to elements, by visual id. Called on
/// the app thread between event batches; each returns false if the element is gone or can't do it.
/// </summary>
public interface ISemanticActions
{
    /// <summary>Moves keyboard focus to a focusable element.</summary>
    bool Focus(int visualId);

    /// <summary>Does what a click does: presses a button or menu item, toggles a checkbox or switch.</summary>
    bool Activate(int visualId);

    /// <summary>Sets a slider's value (clamped and stepped as the slider does).</summary>
    bool SetValue(int visualId, double value);

    /// <summary>Replaces a text field's text (an undoable edit).</summary>
    bool SetText(int visualId, string text);

    /// <summary>
    /// Replaces a text field's characters from <paramref name="start"/> to <paramref name="end"/> (UTF-16) with
    /// <paramref name="text"/>, as typing or deleting there would: an undoable edit that keeps the rest, formatting
    /// included. False if it isn't a text field.
    /// </summary>
    bool ReplaceText(int visualId, int start, int end, string text) => false;

    /// <summary>Sets a text field's selection (UTF-16 indexes; equal for a plain caret).</summary>
    bool Select(int visualId, int anchor, int caret);

    /// <summary>Moves a slider or other stepped control one step forward (+1) or back (-1), as an arrow key would.</summary>
    bool Step(int visualId, int steps) => false;

    /// <summary>Expands (true) or collapses (false) an expandable element: a click on it if it is in the other state.</summary>
    bool Expand(int visualId, bool expand) => false;

    /// <summary>Scrolls each scroller the element is in so it shows (AT-SPI's ScrollTo, UIA's ScrollIntoView).</summary>
    bool ScrollIntoView(int visualId) => false;
}

/// <summary>
/// A run of a text's characters with the same formatting (UTF-16 offsets into the node's value; end exclusive): a
/// rich-text editor's marks, and whether its words are marked misspelled.
/// </summary>
public readonly record struct TextAttributeRun(int Start, int End, GpuCs.Text.RichMark Marks, bool Misspelled = false);

/// <summary>Formatting and lookup over a semantic tree.</summary>
public static class Semantics
{
    private static string RoleName(Role role) => role switch
    {
        Role.TextField => "textfield",
        Role.ScrollView => "scrollview",
        Role.MenuItem => "menuitem",
        Role.RadioButton => "radio",
        Role.RadioGroup => "radiogroup",
        Role.ComboBox => "combobox",
        Role.ListBox => "listbox",
        Role.TabList => "tablist",
        Role.TabPanel => "tabpanel",
        Role.ProgressBar => "progressbar",
        Role.MenuBar => "menubar",
        Role.CheckMenuItem => "checkmenuitem",
        Role.SpinButton => "spinbutton",
        Role.PasswordText => "password",
        Role.ListItem => "listitem",
        _ => role.ToString().ToLowerInvariant(),
    };

    /// <summary>Parses a role name as <see cref="Dump"/> writes it ("checkbox", "menuitem"), case-insensitively.</summary>
    public static bool TryParseRole(string text, out Role role)
    {
        foreach (Role r in Enum.GetValues<Role>())
            if (string.Equals(RoleName(r), text, StringComparison.OrdinalIgnoreCase)) { role = r; return true; }
        role = Role.None;
        return false;
    }

    /// <summary>
    /// The tree as indented text, one element per line:
    /// <c>checkbox "Wi-Fi" checked focusable key=3 #12 [16,40 140x24]</c>. Stable across runs for the same
    /// state, so it can be diffed or checked in.
    /// </summary>
    public static string Dump(IReadOnlyList<SemanticNode> nodes)
    {
        var sb = new StringBuilder();
        foreach (SemanticNode n in nodes) AppendLine(sb, n, indent: true);
        return sb.ToString();
    }

    /// <summary>
    /// <see cref="Dump(IReadOnlyList{SemanticNode})"/> with each run of three or more hidden siblings (rows
    /// scrolled off screen, a closed page's parts) as its first, in full, and one line naming the rest:
    /// <c>… 24 more hidden: "Row 3", "Row 4", … "Row 26"</c>. A scrolled list's off-screen rows were most of a page's dump.
    /// </summary>
    public static string DumpFolded(IReadOnlyList<SemanticNode> nodes)
    {
        var sb = new StringBuilder();
        int i = 0;
        while (i < nodes.Count)
        {
            SemanticNode n = nodes[i];
            int end = SubtreeEnd(nodes, i);
            if (!n.Is(SemanticState.Visible))
            {
                // The run of hidden siblings starting here, each with its subtree.
                int runEnd = end, count = 1;
                while (runEnd < nodes.Count && nodes[runEnd].Depth == n.Depth && !nodes[runEnd].Is(SemanticState.Visible))
                {
                    runEnd = SubtreeEnd(nodes, runEnd);
                    count++;
                }
                if (count >= 3)
                {
                    for (int k = i; k < end; k++) AppendLine(sb, nodes[k], indent: true);
                    sb.Append(' ', n.Depth * 2).Append("… ").Append((count - 1).ToString(CultureInfo.InvariantCulture)).Append(" more hidden");
                    var labels = new List<string>();
                    for (int k = end; k < runEnd; k = SubtreeEnd(nodes, k))
                        if (LabelOf(nodes, k) is { Length: > 0 } label) labels.Add(label);
                    for (int k = 0; k < labels.Count && k < 2; k++) sb.Append(k == 0 ? ": " : ", ").Append(Quote(labels[k]));
                    if (labels.Count == 3) sb.Append(", ").Append(Quote(labels[2]));
                    else if (labels.Count > 3) sb.Append(", … ").Append(Quote(labels[^1]));
                    sb.Append(" (dump all lists them)\n");
                    i = runEnd;
                    continue;
                }
            }
            AppendLine(sb, n, indent: true);
            i++;
        }
        return sb.ToString();
    }

    private static int SubtreeEnd(IReadOnlyList<SemanticNode> nodes, int i)
    {
        int end = i + 1;
        while (end < nodes.Count && nodes[end].Depth > nodes[i].Depth) end++;
        return end;
    }

    /// <summary>A node's own name, else the first name in its subtree (a row's text), cut at 40 characters.</summary>
    private static string LabelOf(IReadOnlyList<SemanticNode> nodes, int i)
    {
        int end = SubtreeEnd(nodes, i);
        for (int k = i; k < end; k++)
            if (nodes[k].Name is { Length: > 0 } name) return name.Length <= 40 ? name : string.Concat(name.AsSpan(0, 39), "…");
        return "";
    }

    /// <summary>Roles a user operates, which a screen reader can't present without a name, and images (which need alt text or <c>Role(Decoration)</c>).</summary>
    public static bool NeedsName(Role role) =>
        role is Role.Button or Role.Checkbox or Role.Switch or Role.Slider or Role.TextField or Role.MenuItem or Role.Image or Role.Link
            or Role.SpinButton or Role.PasswordText or Role.RadioButton or Role.ComboBox or Role.Option or Role.Tab or Role.CheckMenuItem or Role.Dialog or Role.Alert;

    /// <summary>Every control in the tree that has no name, for a check that an app is usable with a screen reader.</summary>
    public static List<SemanticNode> FindUnnamed(IReadOnlyList<SemanticNode> nodes)
    {
        var found = new List<SemanticNode>();
        foreach (SemanticNode n in nodes)
            if (n.Unnamed) found.Add(n);
        return found;
    }

    internal static void AppendLine(StringBuilder sb, SemanticNode n, bool indent)
    {
        if (indent) sb.Append(' ', n.Depth * 2);
        sb.Append(RoleName(n.Role));
        if (n.Name.Length > 0) sb.Append(' ').Append(Quote(n.Name));
        else if (n.Unnamed) sb.Append(" unnamed");
        if (n.Description.Length > 0) sb.Append(" description=").Append(Quote(n.Description));
        if (n.Value != null)
        {
            sb.Append(" value=");
            if (n.Role == Role.Slider)
                sb.Append(n.Value).Append(" range=").Append(Num(n.Min)).Append("..").Append(Num(n.Max));
            else sb.Append(Quote(n.Value));
        }
        if (n.Role is Role.Checkbox) sb.Append(n.Is(SemanticState.Checked) ? " checked" : n.Is(SemanticState.Mixed) ? " mixed" : " unchecked");
        if (n.Role is Role.Switch) sb.Append(n.Is(SemanticState.Checked) ? " on" : " off");
        if (n.Role is Role.CheckMenuItem) sb.Append(n.Is(SemanticState.Checked) ? " checked" : " unchecked");
        if (n.Role is Role.TreeItem && n.Level > 0) sb.Append(" level=").Append(n.Level);
        if (n.Role is Role.MenuItem or Role.TreeItem && n.Is(SemanticState.Expandable)) sb.Append(n.Is(SemanticState.Expanded) ? " expanded" : " collapsed");
        if (n.Role is Role.RadioButton) sb.Append(n.Is(SemanticState.Checked) ? " checked" : " unchecked");
        if (n.Is(SemanticState.Selected)) sb.Append(" selected");
        if (n.Role is Role.ComboBox) sb.Append(n.Is(SemanticState.Expanded) ? " expanded" : " collapsed");
        if (n.Is(SemanticState.Default)) sb.Append(" default");
        if (n.Is(SemanticState.Placeholder)) sb.Append(" placeholder");
        if (n.Is(SemanticState.Disabled)) sb.Append(" disabled");
        if (n.Is(SemanticState.Busy)) sb.Append(" loading");
        if (n.Is(SemanticState.Invalid)) sb.Append(n.Role == Role.Image ? " failed" : " invalid");
        if (!n.Shortcut.IsNone) sb.Append(" shortcut=").Append(n.Shortcut.ToString());
        if (n.Is(SemanticState.ContextMenu)) sb.Append(" menu");
        if (n.Is(SemanticState.Draggable)) sb.Append(" draggable");
        if (n.Is(SemanticState.DropTarget)) sb.Append(" drop");
        if (n.Is(SemanticState.Focused)) sb.Append(" focused");
        if (n.Is(SemanticState.Focusable) && !n.Is(SemanticState.Focused)) sb.Append(" focusable");
        if (n.Is(SemanticState.Hovered)) sb.Append(" hovered");
        if (n.Is(SemanticState.Pressed)) sb.Append(" pressed");
        if (!n.Is(SemanticState.Visible)) sb.Append(" hidden");
        else if (n.Opacity < 0.999f) sb.Append(" opacity=").Append(Num(n.Opacity));
        if (n.Key is int key) sb.Append(" key=").Append(key.ToString(CultureInfo.InvariantCulture));
        sb.Append(" #").Append(n.VisualId.ToString(CultureInfo.InvariantCulture));
        RectF b = n.Bounds;
        sb.Append(" [").Append(Num(b.X)).Append(',').Append(Num(b.Y)).Append(' ')
          .Append(Num(b.Width)).Append('x').Append(Num(b.Height)).Append(']').Append('\n');
    }

    private static string Num(float v) => MathF.Round(v, 1).ToString("0.#", CultureInfo.InvariantCulture);

    private static string Quote(string s)
    {
        var sb = new StringBuilder(s.Length + 2).Append('"');
        foreach (char c in s)
        {
            if (c == '"' || c == '\\') sb.Append('\\').Append(c);
            else if (c == '\n') sb.Append("\\n");
            else if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
            else sb.Append(c);
        }
        return sb.Append('"').ToString();
    }

    /// <summary>
    /// Elements whose name is <paramref name="name"/> (ordinal; null matches any) and whose role is
    /// <paramref name="role"/> (<see cref="Role.None"/> matches any).
    /// </summary>
    public static List<SemanticNode> FindAll(IReadOnlyList<SemanticNode> nodes, string? name, Role role = Role.None)
    {
        var found = new List<SemanticNode>();
        foreach (SemanticNode n in nodes)
            if ((role == Role.None || n.Role == role) && (name == null || n.Name == name)) found.Add(n);
        return found;
    }

    /// <summary>
    /// What a name that matched nothing was likely meant to be, for an error a person or an agent reads: the same name
    /// with another role, then names differing in case, containing it or contained in it, then a typo or two away,
    /// visible ones first, at most <paramref name="max"/>. The whole tree would be thousands of tokens; this is a few
    /// lines, and <c>dump</c> in a script still lists everything.
    /// </summary>
    public static string Nearest(IReadOnlyList<SemanticNode> nodes, string name, Role role = Role.None, int max = 5)
    {
        var scored = new List<(int Score, int Order, SemanticNode Node)>();
        string lower = name.ToLowerInvariant();
        int typos = Math.Max(2, name.Length / 3);
        for (int i = 0; i < nodes.Count; i++)
        {
            SemanticNode n = nodes[i];
            if (n.Name.Length == 0) continue;
            int score;
            string other = n.Name.ToLowerInvariant();
            if (n.Name == name) score = 0;                    // only the role was wrong
            else if (other == lower) score = 1;
            else if (lower.Length > 1 && other.Length <= 3 * lower.Length + 8 && lower.Length <= 3 * other.Length + 8 // not a paragraph that says it
                     && (other.Contains(lower, StringComparison.Ordinal) || lower.Contains(other, StringComparison.Ordinal)))
                score = 2 + Math.Min(Math.Abs(other.Length - lower.Length), 20);
            else if (Distance(lower, other, typos) is int d and >= 0) score = 30 + d;
            else continue;
            if (role != Role.None && n.Role != role && score > 0) score += 1;
            if (!n.Is(SemanticState.Visible)) score += 10; // scrolled away still beats a worse match: click scrolls to it
            scored.Add((score, i, n));
        }
        if (scored.Count == 0) return " Nothing on the page is named like it; `dump` lists every element.";
        scored.Sort((a, b) => a.Score != b.Score ? a.Score.CompareTo(b.Score) : a.Order.CompareTo(b.Order));
        var sb = new StringBuilder(" Did you mean:");
        var seen = new HashSet<string>();
        int shown = 0;
        foreach ((_, _, SemanticNode n) in scored)
        {
            var line = new StringBuilder();
            AppendLine(line, n, indent: false);
            string text = line.ToString().TrimEnd();
            if (!seen.Add(text)) continue;
            sb.Append("\n  ").Append(text);
            if (++shown == max) break;
        }
        if (scored.Count > shown) sb.Append("\n  (").Append(scored.Count - shown).Append(" more alike; `dump` lists every element)");
        return sb.ToString();
    }

    // Edit distance between a and b, or -1 if over limit (bounded, so a long page costs little).
    private static int Distance(string a, string b, int limit)
    {
        if (Math.Abs(a.Length - b.Length) > limit || b.Length > 128) return -1;
        Span<int> prev = stackalloc int[b.Length + 1], cur = stackalloc int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            int best = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int c = Math.Min(Math.Min(prev[j] + 1, cur[j - 1] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                cur[j] = c;
                best = Math.Min(best, c);
            }
            if (best > limit) return -1;
            Span<int> t = prev; prev = cur; cur = t;
        }
        return prev[b.Length] <= limit ? prev[b.Length] : -1;
    }

    /// <summary>
    /// The one element with this name (and role). Throws with the nearest names if there is none (<see cref="Nearest"/>),
    /// or with the matches if more than one is visible.
    /// </summary>
    private static int? ModalOf(IReadOnlyList<SemanticNode> nodes)
    {
        for (int i = nodes.Count - 1; i >= 0; i--)
            if (nodes[i].Is(SemanticState.Modal)) return i;
        return null;
    }

    private static bool IsInside(IReadOnlyList<SemanticNode> nodes, SemanticNode n, int ancestor)
    {
        for (int p = n.Parent; p >= 0; p = nodes[p].Parent)
            if (p == ancestor) return true;
        return ReferenceEquals(nodes[ancestor], n);
    }

    public static SemanticNode Find(IReadOnlyList<SemanticNode> nodes, string name, Role role = Role.None)
    {
        List<SemanticNode> all = FindAll(nodes, name, role);
        // With a dialog open, what's in it is what can be reached: "Refund" is its button, not the page's behind it.
        if (all.Count > 1 && ModalOf(nodes) is int modal)
        {
            List<SemanticNode> inside = all.FindAll(n => IsInside(nodes, n, modal));
            if (inside.Count > 0) all = inside;
        }
        if (all.Count == 1) return all[0];
        if (all.Count > 1)
        {
            SemanticNode? only = null;
            int visible = 0;
            foreach (SemanticNode n in all)
                if (n.Is(SemanticState.Visible)) { only = n; visible++; }
            if (visible == 1) return only!;
            // A field's label and the field it names: "Email address" means the field, as a click on a label focuses it.
            if (role == Role.None)
            {
                only = null;
                int controls = 0;
                foreach (SemanticNode n in all)
                    if (n.Role != Role.Text && (visible == 0 || n.Is(SemanticState.Visible))) { only = n; controls++; }
                if (controls == 1) return only!;
            }
        }
        string what = role == Role.None ? Quote(name) : $"{RoleName(role)} {Quote(name)}";
        if (all.Count == 0) throw new InvalidOperationException($"No element {what}." + Nearest(nodes, name, role));
        // Several: the matches are what tells them apart, not the whole page.
        var sb = new StringBuilder($"{all.Count} elements match {what}; give one a distinct label or key, or name a role:");
        foreach (SemanticNode n in all) sb.Append("\n  ").Append(n.ToString().Trim());
        throw new InvalidOperationException(sb.ToString());
    }
}
