using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using CushtyUI.Platform;

namespace CushtyUI.Web;

/// <summary>What a screen reader or the browser asked of a mirrored element, through its DOM element.</summary>
public enum SemanticAction
{
    /// <summary>The element took the DOM focus: the app's focus moves to it.</summary>
    Focus,
    /// <summary>A click on it (a screen reader's "activate"): what a click or Enter does.</summary>
    Activate,
    /// <summary>A slider's or other range's value was set (its number).</summary>
    SetValue,
    /// <summary>A text field's characters from start to end were replaced (its text).</summary>
    ReplaceText,
    /// <summary>A text field's selection was set (start is the anchor, end the caret).</summary>
    Select,
    /// <summary>An expandable element was asked to open.</summary>
    Expand,
    /// <summary>An expandable element was asked to close.</summary>
    Collapse,
    /// <summary>The element was asked to be scrolled into view.</summary>
    ScrollIntoView,
}

/// <summary>
/// Mirrors an app's semantic tree into the page as hidden DOM elements over the canvas, so that a browser's
/// accessibility tree (and the screen readers and tools reading it) has what the desktop bridges give UI Automation
/// and AT-SPI: each element's role, name, description, value, state and bounds, the focus, and live announcements.
/// <para>
/// <see cref="Publish"/>, once a frame, describes the tree again only when <see cref="ISemanticTree.SemanticVersion"/>
/// moved, and sends what changed as one message (<see cref="IWebBridge.UpdateSemantics"/>): elements added, changed
/// and removed, and the order when the structure changed, so the page keeps its elements and touches only what
/// changed. Between changes it follows scrolling and motion by the presented bounds alone
/// (<see cref="IWebBridge.MoveSemantics"/>), which allocates nothing: a frame where nothing changed costs one pass
/// over the presented visuals and sends nothing. What the DOM is asked to do comes back through <see cref="Act"/>.
/// </para>
/// </summary>
public sealed class WebSemantics
{
    // What the page was last told of an element.
    private sealed class Mirrored
    {
        public required SemanticNode Node;
        public uint Made;
        public RectF At;
        public bool Stale;
        public bool Seen;
    }

    // States that change with the pointer or that are sent another way (the focus), left out of the comparison.
    private const SemanticState Compared = ~(SemanticState.Hovered | SemanticState.Pressed | SemanticState.Focused
        | SemanticState.Visible);

    // Each moved element in a MoveSemantics batch: its id and x, y, width and height (little-endian int and floats).
    internal const int MoveSize = 20;

    private readonly ISemanticTree _tree;
    private readonly ISemanticActions _actions;
    private readonly IWebBridge _bridge;
    private readonly Dictionary<int, Mirrored> _sent = [];
    private readonly HashSet<int> _present = [];
    private readonly List<int> _gone = [];
    private readonly StringBuilder _json = new();
    private int[] _order = [];
    private int _orderCount;
    private long _version = long.MinValue;
    private int _focus = -1;
    private int[] _ids = [];
    private Mirrored[] _mirroredAt = [];
    private RectF[] _bounds = [];
    private byte[] _moves = new byte[MoveSize * 64];

    public WebSemantics(ISemanticTree tree, ISemanticActions actions, IWebBridge bridge)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(actions);
        ArgumentNullException.ThrowIfNull(bridge);
        (_tree, _actions, _bridge) = (tree, actions, bridge);
    }

    /// <summary>How many elements the page holds.</summary>
    public int Count => _sent.Count;

    /// <summary>How many times the tree was described and its changes sent.</summary>
    public int Updates { get; private set; }

    /// <summary>
    /// Sends the page what changed since the last call: the tree's changes when its version moved, then the bounds of
    /// elements that moved. Call once a frame, after the presentation snapshot is written.
    /// </summary>
    public void Publish()
    {
        long version = _tree.SemanticVersion;
        if (version != _version)
        {
            _version = version;
            Describe();
        }

        Move();
    }

    /// <summary>
    /// Does what the page asked of element <paramref name="visualId"/> (see <see cref="SemanticAction"/>), as the
    /// desktop bridges do: false if the element is gone or can't. The caller commits and renders after it.
    /// </summary>
    public bool Act(SemanticAction action, int visualId, double number = 0, int start = 0, int end = 0,
        string? text = null)
    {
        if (!_sent.TryGetValue(visualId, out Mirrored? mirrored) || _tree.Identity(visualId) != mirrored.Made)
        {
            return false;
        }

        // Whatever it did, the page hears the element again: a value it refused goes back to what the app holds.
        mirrored.Stale = true;
        _version = long.MinValue;
        return action switch
        {
            SemanticAction.Focus => _tree.FocusedVisualId == visualId || _actions.Focus(visualId),
            SemanticAction.Activate => _actions.Activate(visualId)
                || (mirrored.Node.Is(SemanticState.Focusable) && _actions.Focus(visualId)),
            SemanticAction.SetValue => _actions.SetValue(visualId, number),
            SemanticAction.ReplaceText => _actions.ReplaceText(visualId, start, end, text ?? ""),
            SemanticAction.Select => _actions.Select(visualId, start, end),
            SemanticAction.Expand => _actions.Expand(visualId, true),
            SemanticAction.Collapse => _actions.Expand(visualId, false),
            SemanticAction.ScrollIntoView => _actions.ScrollIntoView(visualId),
            _ => false,
        };
    }

    // The tree described again and compared with what the page holds.
    private void Describe()
    {
        IReadOnlyList<SemanticNode> nodes = _tree.GetSemantics();
        Updates++;
        _json.Clear();
        _json.Append('{');
        bool changed = false;

        // Removed: what is no longer in the tree, or whose id is now another element's.
        _present.Clear();
        foreach (SemanticNode node in nodes)
        {
            _present.Add(node.VisualId);
        }

        _gone.Clear();
        foreach ((int visualId, Mirrored mirrored) in _sent)
        {
            if (!_present.Contains(visualId) || _tree.Identity(visualId) != mirrored.Made)
            {
                _gone.Add(visualId);
            }
        }

        if (_gone.Count > 0)
        {
            _json.Append("\"removed\":[");
            for (int i = 0; i < _gone.Count; i++)
            {
                _json.Append(i == 0 ? "" : ",").Append(_gone[i]);
                _sent.Remove(_gone[i]);
            }

            _json.Append("],");
            changed = true;
        }

        // Changed and added elements, each in full.
        _json.Append("\"nodes\":[");
        bool first = true;
        for (int index = 0; index < nodes.Count; index++)
        {
            SemanticNode node = nodes[index];
            bool known = _sent.TryGetValue(node.VisualId, out Mirrored? mirrored);
            if (known && !mirrored!.Stale && Same(mirrored.Node, node))
            {
                mirrored.Node = node;
                continue;
            }

            if (!known)
            {
                mirrored = new Mirrored { Node = node, Made = _tree.Identity(node.VisualId) };
                _sent.Add(node.VisualId, mirrored);
            }

            mirrored!.Node = node;
            mirrored.Stale = false;
            mirrored.At = node.Bounds;
            _json.Append(first ? "" : ",");
            first = false;
            WriteNode(node, index, nodes);
            changed = true;
        }

        _json.Append(']');

        // The order, when the structure changed: each element's id and its parent's (-1 for a window).
        if (OrderChanged(nodes))
        {
            _json.Append(",\"order\":[");
            for (int i = 0; i < _orderCount; i++)
            {
                _json.Append(i == 0 ? "" : ",").Append(_order[i]);
            }

            _json.Append(']');
            changed = true;
        }

        // What appeared that a screen reader should say without moving there: a toast, a status, an alert.
        // What was there when the page loaded is read with it, not announced.
        bool announcing = false;
        for (int index = 0; index < nodes.Count; index++)
        {
            SemanticNode node = nodes[index];
            if (node.Role is not (Role.Notification or Role.Status or Role.Alert)
                || _sent[node.VisualId].Seen)
            {
                continue;
            }

            _sent[node.VisualId].Seen = true;
            string words = Words(node, index, nodes);
            if (words.Length == 0 || Updates == 1)
            {
                continue;
            }

            _json.Append(announcing ? "," : ",\"announce\":[");
            announcing = true;
            _json.Append("{\"text\":");
            WriteString(words);
            _json.Append(",\"assertive\":").Append(node.Role == Role.Alert ? "true" : "false").Append('}');
        }

        if (announcing)
        {
            _json.Append(']');
            changed = true;
        }

        // The elements whose bounds Move follows, in the tree's order.
        if (_ids.Length < _sent.Count)
        {
            int size = Math.Max(_sent.Count, _ids.Length * 2);
            (_ids, _mirroredAt, _bounds) = (new int[size], new Mirrored[size], new RectF[size]);
        }

        for (int index = 0; index < nodes.Count; index++)
        {
            _ids[index] = nodes[index].VisualId;
            _mirroredAt[index] = _sent[nodes[index].VisualId];
        }

        int focus = _tree.FocusedVisualId;
        if (focus != _focus || changed)
        {
            _focus = focus;
            _json.Append(",\"focus\":").Append(focus).Append('}');
            _bridge.UpdateSemantics(_json.ToString());
        }
    }

    private bool OrderChanged(IReadOnlyList<SemanticNode> nodes)
    {
        int count = nodes.Count * 2;
        bool changed = count != _orderCount;
        if (_order.Length < count)
        {
            Array.Resize(ref _order, Math.Max(count, _order.Length * 2));
        }

        for (int i = 0; i < nodes.Count; i++)
        {
            SemanticNode node = nodes[i];
            int parent = node.Parent < 0 ? -1 : nodes[node.Parent].VisualId;
            changed |= _order[2 * i] != node.VisualId || _order[(2 * i) + 1] != parent;
            _order[2 * i] = node.VisualId;
            _order[(2 * i) + 1] = parent;
        }

        _orderCount = count;
        return changed;
    }

    // The bounds of elements that moved since the page last heard where they are.
    private void Move()
    {
        if (_sent.Count == 0)
        {
            return;
        }

        int count = _sent.Count;
        for (int i = 0; i < count; i++)
        {
            _bounds[i] = _mirroredAt[i].At;
        }

        if (!_tree.TryGetBounds(_ids.AsSpan(0, count), _bounds.AsSpan(0, count)))
        {
            return;
        }

        int moved = 0;
        for (int i = 0; i < count; i++)
        {
            Mirrored mirrored = _mirroredAt[i];
            RectF bounds = _bounds[i];
            int visualId = _ids[i];
            if (Near(mirrored.At, bounds))
            {
                continue;
            }

            mirrored.At = bounds;
            if (_moves.Length < (moved + 1) * MoveSize)
            {
                Array.Resize(ref _moves, _moves.Length * 2);
            }

            Span<byte> move = _moves.AsSpan(moved * MoveSize, MoveSize);
            BinaryPrimitives.WriteInt32LittleEndian(move, visualId);
            BinaryPrimitives.WriteSingleLittleEndian(move[4..], bounds.X);
            BinaryPrimitives.WriteSingleLittleEndian(move[8..], bounds.Y);
            BinaryPrimitives.WriteSingleLittleEndian(move[12..], bounds.Width);
            BinaryPrimitives.WriteSingleLittleEndian(move[16..], bounds.Height);
            moved++;
        }

        if (moved > 0)
        {
            _bridge.MoveSemantics(_moves.AsSpan(0, moved * MoveSize));
        }
    }

    // A quarter pixel is no move: motion settling in the last bits of a float doesn't send the page anything.
    private static bool Near(RectF was, RectF now) =>
        MathF.Abs(was.X - now.X) < 0.25f && MathF.Abs(was.Y - now.Y) < 0.25f
        && MathF.Abs(was.Width - now.Width) < 0.25f && MathF.Abs(was.Height - now.Height) < 0.25f;

    private static bool Same(SemanticNode was, SemanticNode now) =>
        was.Role == now.Role
        && was.Name == now.Name
        && was.Value == now.Value
        && (was.State & Compared) == (now.State & Compared)
        && was.Description == now.Description
        && was.Level == now.Level
        && was.Min.Equals(now.Min)
        && was.Max.Equals(now.Max)
        && was.Step.Equals(now.Step)
        && was.Number.Equals(now.Number)
        && was.Caret == now.Caret
        && was.Anchor == now.Anchor
        && was.MultiLine == now.MultiLine;

    private void WriteNode(SemanticNode node, int index, IReadOnlyList<SemanticNode> nodes)
    {
        (string tag, string? role) = Element(node);
        _json.Append("{\"i\":").Append(node.VisualId);
        _json.Append(",\"t\":\"").Append(tag).Append('"');
        if (role != null)
        {
            _json.Append(",\"r\":\"").Append(role).Append('"');
        }

        _json.Append(",\"n\":");
        WriteString(node.Name);
        if (node.Description.Length > 0)
        {
            _json.Append(",\"d\":");
            WriteString(node.Description);
        }

        if (node.Language != null)
        {
            _json.Append(",\"lg\":");
            WriteString(node.Language);
        }

        if (node.Value != null)
        {
            _json.Append(",\"v\":");
            WriteString(node.Value);
        }

        _json.Append(",\"s\":").Append((uint)(node.State & Compared));
        if (node.Level > 0)
        {
            _json.Append(",\"l\":").Append(node.Level);
        }

        if (HasRange(node.Role))
        {
            _json.Append(",\"lo\":");
            WriteNumber(node.Min);
            _json.Append(",\"hi\":");
            WriteNumber(node.Max);
            _json.Append(",\"st\":");
            WriteNumber(node.Step);
            _json.Append(",\"nu\":");
            WriteNumber(double.IsNaN(node.Number) ? ValueNumber(node) : node.Number);
        }

        if (node.Caret >= 0)
        {
            int anchor = node.Anchor < 0 ? node.Caret : node.Anchor;
            _json.Append(",\"c\":").Append(node.Caret).Append(",\"a\":").Append(anchor);
        }

        bool parent = index + 1 < nodes.Count && nodes[index + 1].Parent == index;
        if (node.Role == Role.TreeItem && parent)
        {
            _json.Append(",\"p\":true");
        }

        _json.Append(",\"x\":");
        WriteNumber(node.Bounds.X);
        _json.Append(",\"y\":");
        WriteNumber(node.Bounds.Y);
        _json.Append(",\"w\":");
        WriteNumber(node.Bounds.Width);
        _json.Append(",\"h\":");
        WriteNumber(node.Bounds.Height);
        _json.Append('}');
    }

    // A slider's, progress bar's, number field's or divider's value as a number, from its text.
    private static double ValueNumber(SemanticNode node) =>
        double.TryParse(node.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
            ? number
            : double.NaN;

    private static bool HasRange(Role role) =>
        role is Role.Slider or Role.ProgressBar or Role.SpinButton or Role.Separator;

    // What an announced element says: its name, else the names in its subtree, in order.
    private static string Words(SemanticNode node, int index, IReadOnlyList<SemanticNode> nodes)
    {
        if (node.Name.Length > 0)
        {
            return node.Name;
        }

        var words = new StringBuilder();
        for (int i = index + 1; i < nodes.Count && nodes[i].Depth > node.Depth; i++)
        {
            if (nodes[i].Name.Length > 0 && nodes[i].Role is not (Role.Button or Role.Decoration))
            {
                words.Append(words.Length > 0 ? " " : "").Append(nodes[i].Name);
            }
        }

        return words.ToString();
    }

    /// <summary>
    /// The DOM element that stands for a node and its ARIA role: a text field is an <c>input</c> (a password's of
    /// type password, several lines a <c>textarea</c>) so the browser can read and set its value and caret, a slider
    /// an <c>input type=range</c>, text a <c>span</c>, the rest a <c>div</c>; null for no role (plain text).
    /// </summary>
    internal static (string Tag, string? Role) Element(SemanticNode node) => node.Role switch
    {
        Role.TextField when node.MultiLine => ("textarea", null),
        Role.TextField => ("input", null),
        Role.PasswordText => ("password", null),
        Role.SpinButton => ("input", "spinbutton"),
        Role.Slider => ("range", "slider"),
        Role.Text => ("span", null),
        _ => ("div", AriaRole(node.Role)),
    };

    internal static string? AriaRole(Role role) => role switch
    {
        Role.Window => "region",
        Role.Group or Role.Popup or Role.ScrollView => "group",
        Role.Button => "button",
        Role.Checkbox => "checkbox",
        Role.Switch => "switch",
        Role.Slider => "slider",
        Role.TextField or Role.PasswordText => "textbox",
        Role.List => "list",
        Role.ListItem => "listitem",
        Role.Menu => "menu",
        Role.MenuItem => "menuitem",
        Role.CheckMenuItem => "menuitemcheckbox",
        Role.RadioMenuItem => "menuitemradio",
        Role.MenuBar => "menubar",
        Role.Tooltip => "tooltip",
        Role.Image => "img",
        Role.Link => "link",
        Role.RadioButton => "radio",
        Role.RadioGroup => "radiogroup",
        Role.ComboBox => "combobox",
        Role.ListBox => "listbox",
        Role.Option => "option",
        Role.TabList => "tablist",
        Role.Tab => "tab",
        Role.TabPanel => "tabpanel",
        Role.ProgressBar => "progressbar",
        Role.Dialog => "dialog",
        Role.Alert => "alertdialog",
        Role.Separator => "separator",
        Role.Tree => "tree",
        Role.TreeItem => "treeitem",
        Role.Table => "table",
        Role.TableRow => "row",
        Role.TableCell => "cell",
        Role.ColumnHeader => "columnheader",
        Role.SpinButton => "spinbutton",
        Role.Notification or Role.Status => "status",
        Role.Heading => "heading",
        Role.ToolBar => "toolbar",
        Role.Document => "document",
        Role.BlockQuote => "blockquote",
        Role.Main => "main",
        Role.Navigation => "navigation",
        Role.Region => "region",
        Role.Complementary => "complementary",
        Role.Article => "article",
        Role.Log => "log",
        _ => null,
    };

    private void WriteNumber(double value)
    {
        if (double.IsFinite(value))
        {
            _json.Append(Math.Round(value, 2).ToString(CultureInfo.InvariantCulture));
        }
        else
        {
            _json.Append("null");
        }
    }

    private void WriteString(string text)
    {
        _json.Append('"');
        foreach (char letter in text)
        {
            switch (letter)
            {
                case '"':
                    _json.Append("\\\"");
                    break;
                case '\\':
                    _json.Append("\\\\");
                    break;
                case '\n':
                    _json.Append("\\n");
                    break;
                case '\r':
                    _json.Append("\\r");
                    break;
                case '\t':
                    _json.Append("\\t");
                    break;
                default:
                    if (letter < ' ')
                    {
                        _json.Append("\\u").Append(((int)letter).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        _json.Append(letter);
                    }

                    break;
            }
        }

        _json.Append('"');
    }
}
