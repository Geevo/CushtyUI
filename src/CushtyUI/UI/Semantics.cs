using System.Globalization;
using System.Text;
using CushtyUI.Platform;

namespace CushtyUI;

/// <summary>
/// What an element is, for accessibility and for tools that find elements by role and name. Most elements
/// get theirs from how they were built (a <c>Checkbox</c> is a checkbox, a clickable box is a button, a
/// <c>Virtualize</c> list is a list); <c>Role(...)</c> overrides it.
/// </summary>
public enum Role : byte
{
    /// <summary>Not set: worked out from the element (see <see cref="Role"/>).</summary>
    None,
    /// <summary>
    /// A plain container. Left out of the semantic tree unless it has a label; its children are kept.
    /// </summary>
    Group,
    /// <summary>Drawn but not meaningful (a check mark, an icon next to a label): left out with its subtree.</summary>
    Decoration,
    /// <summary>The window itself.</summary>
    Window,
    /// <summary>Text to read: a <c>Text</c>.</summary>
    Text,
    /// <summary>A <c>Button</c>, or anything else a click acts on.</summary>
    Button,
    /// <summary>A <c>Checkbox</c>: checked, not, or partly.</summary>
    Checkbox,
    /// <summary>A <c>Switch</c>: on or off.</summary>
    Switch,
    /// <summary>A <c>Slider</c>: a value between two others, which the arrows move.</summary>
    Slider,
    /// <summary>A <c>TextField</c>: text that can be edited.</summary>
    TextField,
    /// <summary>A list of rows.</summary>
    List,
    /// <summary>Content that scrolls.</summary>
    ScrollView,
    /// <summary>A panel over the page, such as a popup's.</summary>
    Popup,
    /// <summary>An open menu.</summary>
    Menu,
    /// <summary>One line of a menu.</summary>
    MenuItem,
    /// <summary>The words shown as the pointer rests on something.</summary>
    Tooltip,
    /// <summary>
    /// An <c>Image</c>. Named by its <c>Label</c>; one that says nothing should be a <see cref="Decoration"/>.
    /// </summary>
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
    /// <summary>
    /// A <c>Split</c>'s divider: its value is the first pane's size, between a minimum and a maximum.
    /// </summary>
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
    /// <summary>
    /// An item of a <see cref="List"/> that is neither an option nor a row: a chip in a <c>ChipField</c>.
    /// </summary>
    ListItem,
    /// <summary>
    /// A heading over a part of the window: a list's title, a dialog's section. Screen readers jump between them.
    /// </summary>
    Heading,
    /// <summary>A row of buttons that act on something (a list's selection, an editor's text).</summary>
    ToolBar,
    /// <summary>
    /// Content to read rather than a set of controls: a viewer's text or bytes, as the web's <c>role="document"</c>.
    /// A screen reader browses it line by line. Name it (<c>label:</c>), as "Text" or "Bytes".
    /// </summary>
    Document,
    /// <summary>
    /// Text quoted from elsewhere, as the web's <c>&lt;blockquote&gt;</c>: a Markdown <c>&gt;</c> block's lines.
    /// </summary>
    BlockQuote,
    // Landmarks: the parts of a window a screen reader lists and jumps between, as the web's. Put the role on the
    // container, Column(role: Role.Navigation), and name it where a window has two of one kind (label: "Sessions").
    /// <summary>
    /// The window's main content, one a window: a chat's conversation, an editor's file. <c>Content(title)</c> makes
    /// one and names the window after it.
    /// </summary>
    Main,
    /// <summary>The links or tabs that move between pages or places: a sidebar's list of pages.</summary>
    Navigation,
    /// <summary>A part of the window worth jumping to that is none of the others. Name it (<c>label:</c>).</summary>
    Region,
    /// <summary>Content beside the main content that supports it, as the web's <c>&lt;aside&gt;</c>: a details
    /// panel.</summary>
    Complementary,
    /// <summary>One self-contained item in a feed or conversation: a chat message, a post.</summary>
    Article,
    /// <summary>A list that grows as things happen, newest last: a chat's messages, a build's output.</summary>
    Log,
    /// <summary>
    /// A menu item that is one choice of several, checked when it is the one picked:
    /// <c>MenuCheck("Dark", _dark, PickDarkCommand, role: Role.RadioMenuItem)</c>.
    /// </summary>
    RadioMenuItem,
    /// <summary>
    /// An icon in the system's tray (<c>TrayIcon</c>), its menu's items in it. Not in the window: a script and a test
    /// find it, a screen reader has it from the system.
    /// </summary>
    TrayIcon,
}

/// <summary>A container whose items are one Tab stop, moved between with the arrow keys.</summary>
public enum Roving : byte
{
    /// <summary>Not such a container: each item is a Tab stop.</summary>
    None,
    /// <summary>Radio buttons: all four arrows move, and round from the last to the first.</summary>
    Radio,
    /// <summary>Tabs: Left and Right move, or Up and Down too in tabs down the page; Home and End.</summary>
    Tabs,
    /// <summary>A segmented control: Left and Right move; Home and End.</summary>
    Segments,
    /// <summary>A list of rows, a virtual one too: its state moves by row, and to its ends.</summary>
    List,
    /// <summary>Cells in rows and columns, a calendar's days: its state moves by cell and by row.</summary>
    Grid,
    /// <summary>A list box's options: Up and Down move and stop at the ends; Home and End.</summary>
    Options,
}

// What an element is to a text of several paragraphs (Edits, ShowsBlock): the one that holds them, or one of them
// (OptionIndex holds which).
internal enum DocumentPart : byte
{
    None,
    Document,
    Block,
}

/// <summary>What a screen reader or a test can say of an element beside its name and value.</summary>
[Flags]
public enum SemanticState : uint
{
    /// <summary>Nothing to say.</summary>
    None = 0,
    /// <summary>Keyboard focus is on it.</summary>
    Focused = 1,
    /// <summary>Tab can reach it (clickable, a text field or a slider).</summary>
    Focusable = 2,
    /// <summary>A checkbox that is checked or a switch that is on.</summary>
    Checked = 4,
    /// <summary>The pointer is on it.</summary>
    Hovered = 8,
    /// <summary>The mouse button or a key is down on it.</summary>
    Pressed = 16,
    /// <summary>Some of it is on screen: presented, inside its clips, and not under opacity 0.</summary>
    Visible = 32,
    /// <summary>A text field showing its placeholder (its value is empty).</summary>
    Placeholder = 64,
    /// <summary>Turned off with <c>Disabled()</c> (its own or an ancestor's): takes no input, not focusable.</summary>
    Disabled = 128,
    /// <summary>An image still loading.</summary>
    Busy = 256,
    /// <summary>
    /// An image that failed to load (nothing is drawn), or a field whose value is wrong (<c>Error</c>, <c>Field</c>).
    /// </summary>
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
    /// <summary>
    /// The open dialog that holds the keyboard and pointer: what's outside it can't be reached until it shuts.
    /// </summary>
    Modal = 524288,
    /// <summary>
    /// Shows a value that can't be changed here (<c>ReadOnly()</c>): takes no input, as disabled, but isn't.
    /// </summary>
    ReadOnly = 1048576,
}

/// <summary>
/// One element of the semantic tree: what it is, what it is called, its state and where it is on screen.
/// </summary>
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
    int VisualId,
    int Parent,
    int Depth,
    Role Role,
    string Name,
    string? Value,
    SemanticState State,
    RectF Bounds,
    float Opacity,
    int? Key,
    double Min = 0,
    double Max = 0,
    double Step = 0,
    int Caret = -1,
    int Anchor = -1)
{
    /// <summary>Whether all of <paramref name="state"/> is so of it: <c>node.Is(SemanticState.Checked)</c>.</summary>
    public bool Is(SemanticState state) => (State & state) == state;

    /// <summary>
    /// What a screen reader says after the name: <c>Description()</c>, a <c>DescribedBy()</c> element's text, or a
    /// tooltip.
    /// </summary>
    public string Description { get; init; } = "";

    /// <summary>
    /// The language its words are in where it isn't the window's (<c>Language("ar")</c> on it or what it's in), a
    /// BCP 47 tag; null in the window's, <see cref="AppLanguage.Shown"/>.
    /// </summary>
    public string? Language { get; init; }

    /// <summary>Visual id of the element whose text names this one (<c>LabelledBy()</c>), or 0.</summary>
    public int LabelledBy { get; init; }

    /// <summary>Visual id of the element whose text describes this one (<c>DescribedBy()</c>), or 0.</summary>
    public int DescribedBy { get; init; }

    /// <summary>
    /// A link's characters in its paragraph's text (its parent's name): UTF-16 start, or -1 when not a link.
    /// </summary>
    public int LinkStart { get; init; } = -1;

    /// <summary>A link's end (exclusive) in its paragraph's text.</summary>
    public int LinkEnd { get; init; } = -1;

    /// <summary>Text that holds several lines (a rich-text editor); a text field otherwise holds one.</summary>
    public bool MultiLine { get; init; }

    /// <summary>
    /// A rich-text editor's formatted runs in <see cref="Value"/>, in order; text between them is plain. Null
    /// elsewhere.
    /// </summary>
    public IReadOnlyList<TextAttributeRun>? TextRuns { get; init; }

    /// <summary>A rich-text link's address; null for anything else.</summary>
    public string? Uri { get; init; }

    /// <summary>A tree item's level, 1 at the top, or a heading's, 1 to 6; 0 for anything else.</summary>
    public int Level { get; init; }

    /// <summary>
    /// The value as a number when <see cref="Value"/> may not read as one: words (<c>ValueText</c>), or a number
    /// field's text being typed, which holds its last value meanwhile; NaN otherwise.
    /// </summary>
    public double Number { get; init; } = double.NaN;

    /// <summary>The keyboard shortcut that does what activating it does (<c>Shortcut()</c>), or none.</summary>
    public KeyChord Shortcut { get; init; }

    /// <summary>
    /// A tray icon or something in its menu: not in the window, so it has no place to point at there, and nothing for
    /// the window's own screen reader tree.
    /// </summary>
    internal bool InTray { get; init; }

    /// <summary>A menu's entry with a <c>MenuSeparator</c> before it, for a menu the system draws.</summary>
    internal bool AfterSeparator { get; init; }

    /// <summary>
    /// A control that a screen reader can't name: it needs text, a <c>Label()</c> or a <c>LabelledBy()</c>.
    /// </summary>
    public bool Unnamed => Name.Length == 0 && Semantics.NeedsName(Role);

    /// <summary>One line: role, quoted name, value, states, key, id and bounds.</summary>
    public override string ToString() => ToString(int.MaxValue);

    /// <summary>
    /// The element as one line, its name, description and value cut to their first <paramref name="longest"/>
    /// characters, with how many there are: a field holding a document says so in a line rather than printing it.
    /// </summary>
    public string ToString(int longest)
    {
        var builder = new StringBuilder();
        Semantics.AppendLine(builder, this, indent: false, longest);
        return builder.ToString();
    }
}

/// <summary>Something that can describe its elements as a semantic tree (an <see cref="ElementTree{TMsg}"/>).</summary>
public interface ISemanticTree
{
    /// <summary>
    /// The semantic tree in pre-order, window first. Allocates: for tools, tests and accessibility, not per frame.
    /// </summary>
    IReadOnlyList<SemanticNode> GetSemantics();

    /// <summary>Visual id of the keyboard-focused element, or -1.</summary>
    int FocusedVisualId { get; }

    /// <summary>
    /// Changes whenever the tree may describe itself differently: a render, a focus move, a caret or
    /// selection move. Presented bounds can move (scrolling, motion) without it changing.
    /// </summary>
    long SemanticVersion { get; }

    /// <summary>
    /// Which element a visual id is now, 0 if none (or if the tree doesn't say): a visual id is used again once its
    /// element is gone, so two elements at one id, one after the other, have different numbers.
    /// </summary>
    uint Identity(int visualId) => 0;

    /// <summary>
    /// Where each of these elements is now, as <see cref="SemanticNode.Bounds"/> would say, without describing the
    /// tree: presented bounds move with scrolling and motion while <see cref="SemanticVersion"/> stays. An element
    /// that is gone keeps what <paramref name="bounds"/> held. False when the tree can't say. Allocates nothing once
    /// its buffers have grown, so a bridge can follow scrolling each frame.
    /// </summary>
    bool TryGetBounds(ReadOnlySpan<int> visualIds, Span<RectF> bounds) => false;

    /// <summary>
    /// A number for what the menu bar says (how many titles, and each one's text), the same while that is whatever
    /// else changes; 0 with no bar. Read without describing the tree, it allocates nothing: a host that shows the bar
    /// in the system's own (a Mac's) reads the titles again only when it changes.
    /// </summary>
    long MenuBarSignature => 0;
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

    /// <summary>
    /// Moves a slider or other stepped control one step forward (+1) or back (-1), as an arrow key would.
    /// </summary>
    bool Step(int visualId, int steps) => false;

    /// <summary>
    /// Expands (true) or collapses (false) an expandable element: a click on it if it is in the other state.
    /// </summary>
    bool Expand(int visualId, bool expand) => false;

    /// <summary>
    /// Adds a list's item to its selection (true) or takes it out (false), the rest kept, as Ctrl+click does on a
    /// table's row (UIA's AddToSelection and RemoveFromSelection). False if its list selects one item only.
    /// </summary>
    bool SelectItem(int visualId, bool selected) => false;

    /// <summary>
    /// Scrolls each scroller the element is in so it shows (AT-SPI's ScrollTo, UIA's ScrollIntoView).
    /// </summary>
    bool ScrollIntoView(int visualId) => false;
}

/// <summary>
/// A run of a text's characters with the same formatting (UTF-16 offsets into the node's value; end exclusive): a
/// rich-text editor's marks, and whether its words are marked misspelled.
/// </summary>
public readonly record struct TextAttributeRun(int Start, int End, Text.RichMark Marks, bool Misspelled = false);

/// <summary>Formatting and lookup over a semantic tree.</summary>
public static class Semantics
{
    internal static string RoleName(Role role) => role switch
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
        Role.RadioMenuItem => "radiomenuitem",
        Role.TrayIcon => "trayicon",
        Role.SpinButton => "spinbutton",
        Role.PasswordText => "password",
        Role.ListItem => "listitem",
        _ => role.ToString().ToLowerInvariant(),
    };

    /// <summary>
    /// Parses a role name as <see cref="Dump"/> writes it ("checkbox", "menuitem"), case-insensitively.
    /// </summary>
    public static bool TryParseRole(string text, out Role role)
    {
        foreach (Role candidate in Enum.GetValues<Role>())
        {
            if (string.Equals(RoleName(candidate), text, StringComparison.OrdinalIgnoreCase))
            {
                role = candidate;
                return true;
            }
        }

        role = Role.None;
        return false;
    }

    /// <summary>
    /// The tree as indented text, one element per line:
    /// <c>checkbox "Wi-Fi" checked focusable id=3 #12 [16,40 140x24]</c>. Stable across runs for the same
    /// state, so it can be diffed or checked in.
    /// </summary>
    /// <param name="nodes">The tree, as <see cref="ElementTree{TMsg}.GetSemantics"/> gives it.</param>
    /// <param name="longest">How many characters of a name, description or value to show (see
    /// <see cref="SemanticNode.ToString(int)"/>); all of them by default.</param>
    public static string Dump(IReadOnlyList<SemanticNode> nodes, int longest = int.MaxValue)
    {
        var builder = new StringBuilder();
        foreach (SemanticNode node in nodes)
        {
            AppendLine(builder, node, indent: true, longest);
        }

        return builder.ToString();
    }

    /// <summary>
    /// <c>Dump</c> with each run of three or more hidden siblings (rows
    /// scrolled off screen, a closed page's parts) as its first, in full, and one line naming the rest:
    /// <c>… 24 more hidden: "Row 3", "Row 4", … "Row 26"</c>. A scrolled list's off-screen rows were most of a page's
    /// dump.
    /// </summary>
    public static string DumpFolded(IReadOnlyList<SemanticNode> nodes, int longest = int.MaxValue)
    {
        var builder = new StringBuilder();
        int index = 0;
        while (index < nodes.Count)
        {
            SemanticNode node = nodes[index];
            int end = SubtreeEnd(nodes, index);
            if (!node.Is(SemanticState.Visible))
            {
                // The run of hidden siblings starting here, each with its subtree.
                int runEnd = end;
                int count = 1;
                while (runEnd < nodes.Count
                    && nodes[runEnd].Depth == node.Depth
                    && !nodes[runEnd].Is(SemanticState.Visible))
                {
                    runEnd = SubtreeEnd(nodes, runEnd);
                    count++;
                }

                if (count >= 3)
                {
                    for (int inner = index; inner < end; inner++)
                    {
                        AppendLine(builder, nodes[inner], indent: true, longest);
                    }

                    builder.Append(' ', node.Depth * 2)
                        .Append("… ")
                        .Append((count - 1).ToString(CultureInfo.InvariantCulture))
                        .Append(" more hidden");
                    var labels = new List<string>();
                    for (int sibling = end; sibling < runEnd; sibling = SubtreeEnd(nodes, sibling))
                    {
                        if (LabelOf(nodes, sibling) is { Length: > 0 } label)
                        {
                            labels.Add(label);
                        }
                    }

                    for (int shownLabel = 0; shownLabel < labels.Count && shownLabel < 2; shownLabel++)
                    {
                        builder.Append(shownLabel == 0 ? ": " : ", ").Append(Quote(labels[shownLabel], longest));
                    }

                    if (labels.Count == 3)
                    {
                        builder.Append(", ").Append(Quote(labels[2], longest));
                    }
                    else if (labels.Count > 3)
                    {
                        builder.Append(", … ").Append(Quote(labels[^1], longest));
                    }

                    builder.Append(" (dump all lists them)\n");
                    index = runEnd;
                    continue;
                }
            }

            AppendLine(builder, node, indent: true, longest);
            index++;
        }

        return builder.ToString();
    }

    private static int SubtreeEnd(IReadOnlyList<SemanticNode> nodes, int start)
    {
        int end = start + 1;
        while (end < nodes.Count && nodes[end].Depth > nodes[start].Depth)
        {
            end++;
        }

        return end;
    }

    /// <summary>A node's own name, else the first name in its subtree (a row's text), cut at 40 characters.</summary>
    private static string LabelOf(IReadOnlyList<SemanticNode> nodes, int start)
    {
        int end = SubtreeEnd(nodes, start);
        for (int inner = start; inner < end; inner++)
        {
            if (nodes[inner].Name is { Length: > 0 } name)
            {
                return name.Length <= 40 ? name : string.Concat(name.AsSpan(0, 39), "…");
            }
        }

        return "";
    }

    /// <summary>
    /// Roles a user operates, which a screen reader can't present without a name, and images (which need alt text or
    /// <c>Role(Decoration)</c>).
    /// </summary>
    public static bool NeedsName(Role role) =>
        role is Role.Button or Role.Checkbox or Role.Switch or Role.Slider or Role.TextField or Role.MenuItem
            or Role.Image or Role.Link or Role.SpinButton or Role.PasswordText or Role.RadioButton or Role.ComboBox
            or Role.Option or Role.Tab or Role.CheckMenuItem or Role.RadioMenuItem or Role.Dialog or Role.Alert
            or Role.TrayIcon;

    /// <summary>
    /// Every control in the tree that has no name, for a check that an app is usable with a screen reader.
    /// </summary>
    public static List<SemanticNode> FindUnnamed(IReadOnlyList<SemanticNode> nodes)
    {
        var found = new List<SemanticNode>();
        foreach (SemanticNode node in nodes)
        {
            if (node.Unnamed)
            {
                found.Add(node);
            }
        }

        return found;
    }

    /// <summary>
    /// How many characters of a name, description or value a line written for someone to read shows: the headless
    /// script's <c>find</c>, <c>dump</c> and errors, where a field holding a document would otherwise be the page.
    /// </summary>
    public const int LineLength = 200;

    internal static void AppendLine(StringBuilder builder, SemanticNode node, bool indent, int longest)
    {
        if (indent)
        {
            builder.Append(' ', node.Depth * 2);
        }

        builder.Append(RoleName(node.Role));
        AppendNameAndValue(builder, node, longest);
        AppendRoleState(builder, node);
        AppendStates(builder, node);
        if (node.Key is int key)
        {
            builder.Append(" id=").Append(key.ToString(CultureInfo.InvariantCulture));
        }

        builder.Append(" #").Append(node.VisualId.ToString(CultureInfo.InvariantCulture));
        RectF bounds = node.Bounds;
        builder.Append(" [").Append(Num(bounds.X)).Append(',').Append(Num(bounds.Y)).Append(' ')
          .Append(Num(bounds.Width)).Append('x').Append(Num(bounds.Height)).Append(']').Append('\n');
    }

    private static void AppendNameAndValue(StringBuilder builder, SemanticNode node, int longest)
    {
        if (node.Name.Length > 0)
        {
            builder.Append(' ').Append(Quote(node.Name, longest));
        }
        else if (node.Unnamed)
        {
            builder.Append(" unnamed");
        }

        if (node.Description.Length > 0)
        {
            builder.Append(" description=").Append(Quote(node.Description, longest));
        }

        if (node.Value == null)
        {
            return;
        }

        builder.Append(" value=");
        if (node.Role == Role.Slider)
        {
            builder.Append(node.Value).Append(" range=").Append(Num(node.Min)).Append("..").Append(Num(node.Max));
        }
        else
        {
            builder.Append(Quote(node.Value, longest));
        }
    }

    // What a checkbox, switch, menu item, tree item, heading or radio button is in, by its role.
    private static void AppendRoleState(StringBuilder builder, SemanticNode node)
    {
        bool isChecked = node.Is(SemanticState.Checked);
        if (node.Role is Role.Checkbox)
        {
            string state = isChecked switch
            {
                true => " checked",
                false when node.Is(SemanticState.Mixed) => " mixed",
                false => " unchecked",
            };
            builder.Append(state);
        }

        if (node.Role is Role.Switch)
        {
            builder.Append(isChecked ? " on" : " off");
        }

        if (node.Role is Role.CheckMenuItem or Role.RadioMenuItem)
        {
            builder.Append(isChecked ? " checked" : " unchecked");
        }

        if (node.Role is (Role.TreeItem or Role.Heading) && node.Level > 0)
        {
            builder.Append(" level=").Append(node.Level);
        }

        if (node.Role is Role.MenuItem or Role.TreeItem && node.Is(SemanticState.Expandable))
        {
            builder.Append(node.Is(SemanticState.Expanded) ? " expanded" : " collapsed");
        }

        if (node.Role is Role.RadioButton)
        {
            builder.Append(isChecked ? " checked" : " unchecked");
        }
    }

    // The states any element can be in, in the order a line has always given them.
    private static void AppendStates(StringBuilder builder, SemanticNode node)
    {
        Flag(builder, node, SemanticState.Selected, " selected");
        if (node.Role is Role.ComboBox)
        {
            builder.Append(node.Is(SemanticState.Expanded) ? " expanded" : " collapsed");
        }

        Flag(builder, node, SemanticState.Default, " default");
        Flag(builder, node, SemanticState.Placeholder, " placeholder");
        Flag(builder, node, SemanticState.Disabled, " disabled");
        Flag(builder, node, SemanticState.Busy, " loading");
        Flag(builder, node, SemanticState.Invalid, node.Role == Role.Image ? " failed" : " invalid");
        if (!node.Shortcut.IsNone)
        {
            builder.Append(" shortcut=").Append(node.Shortcut.ToString());
        }

        Flag(builder, node, SemanticState.ContextMenu, " menu");
        Flag(builder, node, SemanticState.Draggable, " draggable");
        Flag(builder, node, SemanticState.DropTarget, " drop");
        Flag(builder, node, SemanticState.Focused, " focused");
        if (node.Is(SemanticState.Focusable) && !node.Is(SemanticState.Focused))
        {
            builder.Append(" focusable");
        }

        Flag(builder, node, SemanticState.Hovered, " hovered");
        Flag(builder, node, SemanticState.Pressed, " pressed");
        if (!node.Is(SemanticState.Visible))
        {
            builder.Append(" hidden");
        }
        else if (node.Opacity < 0.999f)
        {
            builder.Append(" opacity=").Append(Num(node.Opacity));
        }
    }

    private static void Flag(StringBuilder builder, SemanticNode node, SemanticState state, string word)
    {
        if (node.Is(state))
        {
            builder.Append(word);
        }
    }

    private static string Num(float value) => MathF.Round(value, 1).ToString("0.#", CultureInfo.InvariantCulture);

    private static string Num(double value) => Math.Round(value, 1).ToString("0.#", CultureInfo.InvariantCulture);

    // Text in quotes, escaped; past longest characters cut there, with how many it has.
    private static string Quote(string text, int longest = int.MaxValue)
    {
        bool cut = text.Length > longest;
        // not between a surrogate pair's halves
        bool splits = cut && longest > 0 && char.IsHighSurrogate(text[longest - 1]);
        int shown = splits ? longest - 1 : Math.Min(text.Length, longest);
        var quoted = new StringBuilder(shown + 2).Append('"');
        foreach (char character in text.AsSpan(0, shown))
        {
            if (character is '"' or '\\')
            {
                quoted.Append('\\').Append(character);
            }
            else if (character == '\n')
            {
                quoted.Append("\\n");
            }
            else if (character < ' ')
            {
                quoted.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
            }
            else
            {
                quoted.Append(character);
            }
        }

        if (cut)
        {
            quoted.Append("…\" (").Append(text.Length.ToString("N0", CultureInfo.InvariantCulture)).Append(" chars)");
            return quoted.ToString();
        }

        return quoted.Append('"').ToString();
    }

    /// <summary>
    /// Elements whose name is <paramref name="name"/> (ordinal; null matches any) and whose role is
    /// <paramref name="role"/> (<see cref="Role.None"/> matches any).
    /// </summary>
    public static List<SemanticNode> FindAll(IReadOnlyList<SemanticNode> nodes, string? name, Role role = Role.None)
    {
        var found = new List<SemanticNode>();
        foreach (SemanticNode node in nodes)
        {
            if ((role == Role.None || node.Role == role) && (name == null || node.Name == name))
            {
                found.Add(node);
            }
        }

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
            SemanticNode node = nodes[i];
            if (node.Name.Length == 0)
            {
                continue;
            }

            int score;
            string other = node.Name.ToLowerInvariant();
            if (node.Name == name)
            {
                score = 0;                    // only the role was wrong
            }
            else if (other == lower)
            {
                score = 1;
            }
            else if (lower.Length > 1
                && other.Length <= (3 * lower.Length) + 8
                && lower.Length <= (3 * other.Length) + 8 // not a paragraph that says it
                && (other.Contains(lower, StringComparison.Ordinal) || lower.Contains(other, StringComparison.Ordinal)))
            {
                score = 2 + Math.Min(Math.Abs(other.Length - lower.Length), 20);
            }
            else if (Distance(lower, other, typos) is int distance and >= 0)
            {
                score = 30 + distance;
            }
            else
            {
                continue;
            }

            if (role != Role.None && node.Role != role && score > 0)
            {
                score += 1;
            }

            if (!node.Is(SemanticState.Visible))
            {
                score += 10; // scrolled away still beats a worse match: click scrolls to it
            }

            scored.Add((score, i, node));
        }

        if (scored.Count == 0)
        {
            return " Nothing on the page is named like it; `dump` lists every element.";
        }

        scored.Sort((first, second) => first.Score != second.Score
            ? first.Score.CompareTo(second.Score)
            : first.Order.CompareTo(second.Order));
        var message = new StringBuilder(" Did you mean:");
        var seen = new HashSet<string>();
        int shown = 0;
        foreach ((_, _, SemanticNode node) in scored)
        {
            var line = new StringBuilder();
            AppendLine(line, node, indent: false, LineLength);
            string text = line.ToString().TrimEnd();
            if (!seen.Add(text))
            {
                continue;
            }

            message.Append("\n  ").Append(text);
            if (++shown == max)
            {
                break;
            }
        }

        if (scored.Count > shown)
        {
            message.Append("\n  (").Append(scored.Count - shown).Append(" more alike; `dump` lists every element)");
        }

        return message.ToString();
    }

    // Edit distance between a and b, or -1 if over limit (bounded, so a long page costs little).
    private static int Distance(string source, string target, int limit)
    {
        if (Math.Abs(source.Length - target.Length) > limit || target.Length > 128)
        {
            return -1;
        }

        Span<int> previous = stackalloc int[target.Length + 1];
        Span<int> current = stackalloc int[target.Length + 1];
        for (int j = 0; j <= target.Length; j++)
        {
            previous[j] = j;
        }

        for (int i = 1; i <= source.Length; i++)
        {
            current[0] = i;
            int best = i;
            for (int j = 1; j <= target.Length; j++)
            {
                int substitution = source[i - 1] == target[j - 1] ? 0 : 1;
                int cost = Math.Min(Math.Min(previous[j] + 1, current[j - 1] + 1), previous[j - 1] + substitution);
                current[j] = cost;
                best = Math.Min(best, cost);
            }

            if (best > limit)
            {
                return -1;
            }

            Span<int> swap = previous;
            previous = current;
            current = swap;
        }

        return previous[target.Length] <= limit ? previous[target.Length] : -1;
    }

    /// <summary>
    /// The one element with this name (and role). Throws with the nearest names if there is none (<see
    /// cref="Nearest"/>), or with the matches if more than one is visible.
    /// </summary>
    private static int? ModalOf(IReadOnlyList<SemanticNode> nodes)
    {
        for (int i = nodes.Count - 1; i >= 0; i--)
        {
            if (nodes[i].Is(SemanticState.Modal))
            {
                return i;
            }
        }

        return null;
    }

    private static bool IsInside(IReadOnlyList<SemanticNode> nodes, SemanticNode node, int ancestor)
    {
        for (int parent = node.Parent; parent >= 0; parent = nodes[parent].Parent)
        {
            if (parent == ancestor)
            {
                return true;
            }
        }

        return ReferenceEquals(nodes[ancestor], node);
    }

    /// <summary>
    /// The one node with this name, and this role if one is given. Throws where none or several match, saying what is
    /// there.
    /// </summary>
    public static SemanticNode Find(IReadOnlyList<SemanticNode> nodes, string name, Role role = Role.None) =>
        Find(nodes, name, role, match: 0);

    /// <summary>
    /// As <see cref="Find(IReadOnlyList{SemanticNode}, string, Role)"/>, or with <paramref name="match"/> above 0 that
    /// match of several in the order they're listed (a script's <c>click "Rename" #2</c>).
    /// </summary>
    public static SemanticNode Find(IReadOnlyList<SemanticNode> nodes, string name, Role role, int match)
    {
        List<SemanticNode> all = FindAll(nodes, name, role);
        // With a dialog open, what's in it is what can be reached: "Refund" is its button, not the page's behind it.
        if (all.Count > 1 && ModalOf(nodes) is int modal)
        {
            List<SemanticNode> inside = all.FindAll(node => IsInside(nodes, node, modal));
            if (inside.Count > 0)
            {
                all = inside;
            }
        }

        if (match > 0 && match <= all.Count)
        {
            return all[match - 1];
        }

        if (match > 0 && all.Count > 0)
        {
            throw new InvalidOperationException(
                $"#{match} of {all.Count} element(s) matching {Quote(name)}: pick from #1 to #{all.Count}.");
        }

        if (all.Count == 1)
        {
            return all[0];
        }

        if (all.Count > 1)
        {
            SemanticNode? only = null;
            int visible = 0;
            foreach (SemanticNode node in all)
            {
                if (node.Is(SemanticState.Visible))
                {
                    only = node;
                    visible++;
                }
            }

            if (visible == 1)
            {
                return only!;
            }
            // A field's label and the field it names: "Email address" means the field, as a click on a label focuses
            // it.
            if (role == Role.None)
            {
                only = null;
                int controls = 0;
                foreach (SemanticNode node in all)
                {
                    if (node.Role != Role.Text && (visible == 0 || node.Is(SemanticState.Visible)))
                    {
                        only = node;
                        controls++;
                    }
                }

                if (controls == 1)
                {
                    return only!;
                }
            }
        }

        string what = role == Role.None ? Quote(name) : $"{RoleName(role)} {Quote(name)}";
        if (all.Count == 0)
        {
            throw new InvalidOperationException($"No element {what}." + Nearest(nodes, name, role));
        }
        // Several: the matches are what tells them apart, not the whole page.
        var message = new StringBuilder(
            $"{all.Count} elements match {what}; give one a distinct label or key, name a role, or pick one "
                + "(#1 the first):");
        for (int i = 0; i < all.Count; i++)
        {
            message.Append("\n  #").Append(i + 1).Append(' ').Append(all[i].ToString(LineLength).Trim());
        }

        throw new InvalidOperationException(message.ToString());
    }
}
