using System.Globalization;
using System.Text;
using GpuCs.Platform;
using GpuCs.UI;
using GpuCs.Text;

namespace GpuCs.Platform.AtSpi;

// The objects: requests from clients, answered from the semantic tree, and change events.
public sealed unsafe partial class AtSpiBridge
{
    private const string Accessible = "org.a11y.atspi.Accessible", Application = "org.a11y.atspi.Application",
        Component = "org.a11y.atspi.Component", ActionIface = "org.a11y.atspi.Action", ValueIface = "org.a11y.atspi.Value",
        TextIface = "org.a11y.atspi.Text", EditableText = "org.a11y.atspi.EditableText",
        Hypertext = "org.a11y.atspi.Hypertext", Hyperlink = "org.a11y.atspi.Hyperlink",
        Properties = "org.freedesktop.DBus.Properties", EventObject = "org.a11y.atspi.Event.Object";

    [Flags]
    private enum Ifaces : ushort { Accessible = 1, Application = 2, Component = 4, Action = 8, Value = 16, Text = 32, EditableText = 64, Hypertext = 128, Hyperlink = 256 }

    /// <summary>The semantic tree read once, with lookups by visual id and children per element.</summary>
    private sealed class View
    {
        public readonly IReadOnlyList<SemanticNode> Nodes;
        public readonly Dictionary<int, int> Index;
        public readonly List<int>?[] Children;
        public readonly int[] IndexInParent;
        public readonly List<int> Roots = []; // the windows: the application's children
        public readonly int Focused = -1;

        public View(IReadOnlyList<SemanticNode> nodes)
        {
            Nodes = nodes;
            Index = new Dictionary<int, int>(nodes.Count);
            Children = new List<int>?[nodes.Count];
            IndexInParent = new int[nodes.Count];
            for (int i = 0; i < nodes.Count; i++)
            {
                SemanticNode n = nodes[i];
                Index[n.VisualId] = i;
                if (n.Is(SemanticState.Focused)) Focused = i;
                if (n.Parent < 0)
                {
                    IndexInParent[i] = Roots.Count;
                    Roots.Add(i);
                    continue;
                }
                List<int> siblings = Children[n.Parent] ??= [];
                IndexInParent[i] = siblings.Count;
                siblings.Add(i);
            }
        }

        public int ChildCount(int i) => i < 0 ? Roots.Count : Children[i]?.Count ?? 0;

        public int Child(int i, int k)
        {
            List<int>? c = i < 0 ? Roots : Children[i];
            return c != null && (uint)k < (uint)c.Count ? c[k] : -2;
        }

        /// <summary>The window an element is in (its root).</summary>
        public int RootOf(int i)
        {
            while (Nodes[i].Parent >= 0) i = Nodes[i].Parent;
            return i;
        }
    }

    private View? _view, _published;
    private long _publishedVersion = long.MinValue;

    private View BuildView()
    {
        var v = new View(_tree.GetSemantics());
        if (v.Nodes.Count > 0) _mainFrameId = v.Nodes[0].VisualId;
        return v;
    }

    /// <summary>Visual id of the active window, or -1.</summary>
    private int ActiveFrameNow => _frames?.ActiveFrame ?? (_active ? _mainFrameId : -1);

    private View CurrentView() => _view ??= BuildView();

    private sealed class DBusErrorException(string name, string message) : Exception(message)
    {
        public string Name { get; } = name;
    }

    private static string PathOf(View v, int i) => i < 0 ? RootPath : NodePrefix + v.Nodes[i].VisualId.ToString(CultureInfo.InvariantCulture);

    private void WriteRef(View v, int i)
    {
        if (i == -2) _w.Reference("", NullPath);
        else _w.Reference(_bus, PathOf(v, i));
    }

    // Requests ---------------------------------------------------------------------------------------

    private int OnMessage(nint msg)
    {
        int type = DBus.dbus_message_get_type(msg);
        string iface = DBus.Str(DBus.dbus_message_get_interface(msg)) ?? "";
        string member = DBus.Str(DBus.dbus_message_get_member(msg)) ?? "";
        if (type == DBus.MessageSignal)
        {
            if (iface == "org.a11y.atspi.Registry") OnRegistrySignal(msg, member);
            return DBus.HandlerNotYetHandled;
        }
        if (type != DBus.MessageMethodCall) return DBus.HandlerNotYetHandled;
        string path = DBus.Str(DBus.dbus_message_get_path(msg)) ?? "";
        RequestsHandled++;
        if (_trace) Console.Error.WriteLine($"[gpu-cs] accessibility: {path} {iface}.{member}({DBus.Str(DBus.dbus_message_get_signature(msg))})");
        nint reply = 0;
        string? errorName = null, errorText = null;
        try
        {
            reply = Handle(msg, path, iface, member);
            if (reply == 0) (errorName, errorText) = ("org.freedesktop.DBus.Error.UnknownMethod", $"no {iface}.{member} on {path}");
        }
        catch (DBusErrorException e) { (errorName, errorText) = (e.Name, e.Message); }
        catch (ArgumentException e) { (errorName, errorText) = ("org.freedesktop.DBus.Error.InvalidArgs", e.Message); }
        catch (Exception e) { (errorName, errorText) = ("org.freedesktop.DBus.Error.Failed", e.Message); }
        if (errorName != null)
        {
            if (reply != 0) DBus.dbus_message_unref(reply);
            if (_trace) Console.Error.WriteLine($"[gpu-cs] accessibility:   error {errorName}: {errorText}");
            byte* n = DBus.Utf8(errorName), t = DBus.Utf8(errorText ?? "");
            reply = DBus.dbus_message_new_error(msg, n, t);
            DBus.Free(n);
            DBus.Free(t);
        }
        if (DBus.dbus_message_get_no_reply(msg) == 0) DBus.dbus_connection_send(_connection, reply, null);
        DBus.dbus_message_unref(reply);
        return DBus.HandlerHandled;
    }

    private void OnRegistrySignal(nint msg, string member)
    {
        _r.Begin(msg);
        if (member == "EventListenerRegistered")
        {
            string bus = _r.String(), ev = _r.String();
            _listeners.Add((bus, ev));
        }
        else if (member == "EventListenerDeregistered")
        {
            string bus = _r.String(), ev = _r.String();
            // When a client leaves, the registry sends one signal with an empty event: all of that bus's listeners.
            for (int i = _listeners.Count - 1; i >= 0; i--)
                if (_listeners[i].Bus == bus && (ev.Length == 0 || _listeners[i].Event == ev))
                {
                    _listeners.RemoveAt(i);
                    if (ev.Length != 0) break;
                }
        }
        bool was = _listening;
        _listening = _listeners.Count > 0;
        if (_listening && !was)
        {
            // Start from what is there now; changes from here on are announced.
            _published = BuildView();
            _publishedVersion = _tree.SemanticVersion;
            _activeFrameSent = int.MinValue; // announce the windows' state to the newcomer
        }
        if (!_listening) _published = null;
        if (_trace) Console.Error.WriteLine($"[gpu-cs] accessibility: {member}, {_listeners.Count} listeners");
    }

    private nint NewReply(nint msg)
    {
        nint reply = DBus.dbus_message_new_method_return(msg);
        _w.Begin(reply);
        return reply;
    }

    private nint Handle(nint msg, string path, string iface, string member)
    {
        _r.Begin(msg);
        if (iface == "org.freedesktop.DBus.Introspectable" && member == "Introspect")
        {
            nint reply = NewReply(msg);
            _w.String(Introspection);
            return reply;
        }
        if (path == "/org/a11y/atspi/cache")
        {
            if (member != "GetItems") return 0;
            nint reply = NewReply(msg);
            _w.EmptyArray("((so)(so)(so)iiassusau)");
            return reply;
        }
        View v = CurrentView();
        bool hyperlink = path.StartsWith(HyperlinkPrefix, StringComparison.Ordinal);
        int i = hyperlink ? ResolveHyperlink(v, path) : Resolve(v, path);
        Ifaces has = hyperlink ? Ifaces.Hyperlink : InterfacesOf(v, i);
        if (iface == Properties)
        {
            string target = member is "Get" or "GetAll" or "Set" ? _r.String() : "";
            if (!Has(has, target)) throw new DBusErrorException("org.freedesktop.DBus.Error.UnknownInterface", $"{path} has no {target}");
            return member switch
            {
                "Get" => PropertyGet(msg, v, i, target, _r.String()),
                "GetAll" => PropertyGetAll(msg, v, i, target),
                "Set" => PropertySet(msg, v, i, target, _r.String()),
                _ => 0,
            };
        }
        if (!Has(has, iface)) return 0;
        return iface switch
        {
            Accessible => HandleAccessible(msg, v, i, member),
            Application => member switch
            {
                "GetLocale" => StringReply(msg, Locale),
                "GetApplicationBusAddress" => StringReply(msg, ""), // no peer-to-peer connections
                _ => 0,
            },
            Component => HandleComponent(msg, v, i, member),
            ActionIface => HandleAction(msg, v, i, member),
            TextIface => HandleText(msg, v, i, member),
            EditableText => HandleEditable(msg, v, i, member),
            Hypertext => HandleHypertext(msg, v, i, member),
            Hyperlink => HandleHyperlink(msg, v, i, member),
            _ => 0,
        };
    }

    private const string Introspection = """
        <!DOCTYPE node PUBLIC "-//freedesktop//DTD D-BUS Object Introspection 1.0//EN" "http://www.freedesktop.org/standards/dbus/1.0/introspect.dtd">
        <node><interface name="org.a11y.atspi.Accessible"/><interface name="org.a11y.atspi.Component"/><interface name="org.freedesktop.DBus.Properties"/></node>
        """;

    private static int Resolve(View v, string path)
    {
        if (path == RootPath) return -1;
        if (path.StartsWith(NodePrefix, StringComparison.Ordinal)
            && int.TryParse(path.AsSpan(NodePrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int id)
            && v.Index.TryGetValue(id, out int i))
            return i;
        throw new DBusErrorException("org.freedesktop.DBus.Error.UnknownObject", $"{path} is gone");
    }

    private static int ResolveHyperlink(View v, string path)
    {
        if (int.TryParse(path.AsSpan(HyperlinkPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int id)
            && v.Index.TryGetValue(id, out int i) && v.Nodes[i].Role == Role.Link)
            return i;
        throw new DBusErrorException("org.freedesktop.DBus.Error.UnknownObject", $"{path} is gone");
    }

    private static bool Has(Ifaces has, string iface) => iface switch
    {
        Accessible => (has & Ifaces.Accessible) != 0,
        Application => (has & Ifaces.Application) != 0,
        Component => (has & Ifaces.Component) != 0,
        ActionIface => (has & Ifaces.Action) != 0,
        ValueIface => (has & Ifaces.Value) != 0,
        TextIface => (has & Ifaces.Text) != 0,
        EditableText => (has & Ifaces.EditableText) != 0,
        Hypertext => (has & Ifaces.Hypertext) != 0,
        Hyperlink => (has & Ifaces.Hyperlink) != 0,
        _ => false,
    };

    private static Ifaces InterfacesOf(View v, int i)
    {
        if (i < 0) return Ifaces.Accessible | Ifaces.Application;
        var has = Ifaces.Accessible | Ifaces.Component;
        SemanticNode n = v.Nodes[i];
        switch (n.Role)
        {
            case Role.Slider or Role.ProgressBar or Role.Separator: has |= Ifaces.Value; break;
            case Role.TextField or Role.PasswordText:
                has |= Ifaces.Text | Ifaces.EditableText;
                if (LinkCount(v, i) > 0) has |= Ifaces.Hypertext; // a rich editor's links
                break;
            case Role.SpinButton: has |= Ifaces.Value | Ifaces.Text | Ifaces.EditableText; break;
            case Role.Text: has |= Ifaces.Text; if (LinkCount(v, i) > 0) has |= Ifaces.Hypertext; break;
            case Role.ComboBox: has |= Ifaces.Text; break; // its value, read as the displayed text
        }
        if (ActionCount(v, i) > 0) has |= Ifaces.Action;
        return has;
    }

    private static readonly string Locale = (Environment.GetEnvironmentVariable("LC_ALL") is { Length: > 0 } a ? a
        : Environment.GetEnvironmentVariable("LANG") is { Length: > 0 } l ? l : "C").Split('.')[0];

    private nint StringReply(nint msg, string s)
    {
        nint reply = NewReply(msg);
        _w.String(s);
        return reply;
    }

    private nint BoolReply(nint msg, bool b)
    {
        nint reply = NewReply(msg);
        _w.Bool(b);
        return reply;
    }

    private nint IntReply(nint msg, int value)
    {
        nint reply = NewReply(msg);
        _w.Int32(value);
        return reply;
    }

    // Roles and states ----------------------------------------------------------------------------

    private static (uint Role, string Name) RoleOf(View v, int i)
    {
        if (i < 0) return (75, "application");
        SemanticNode n = v.Nodes[i];
        bool inList = n.Parent >= 0 && v.Nodes[n.Parent].Role == Role.List;
        if (inList && n.Role is Role.Text or Role.Button or Role.Group) return (32, "list item");
        return n.Role switch
        {
            Role.Window => (23, "frame"),
            Role.Text => (29, "label"),
            Role.Button => (43, "push button"),
            Role.Checkbox => (7, "check box"),
            Role.Switch => (130, "switch"),
            Role.Slider => (51, "slider"),
            Role.TextField => (79, "entry"),
            Role.SpinButton => (52, "spin button"),
            Role.PasswordText => (40, "password text"),
            Role.List => (31, "list"),
            Role.ScrollView => (49, "scroll pane"),
            Role.Popup => (39, "panel"),
            Role.Menu => (33, "menu"),
            Role.MenuItem => (35, "menu item"),
            Role.Tooltip => (64, "tool tip"),
            Role.Image => (27, "image"),
            Role.Link => (88, "link"),
            Role.Group => (39, "panel"),
            Role.RadioButton => (44, "radio button"),
            Role.RadioGroup => (99, "grouping"),
            Role.ComboBox => (11, "combo box"),
            Role.ListBox => (98, "list box"),
            Role.Option => (32, "list item"),
            Role.TabList => (38, "page tab list"),
            Role.Tab => (37, "page tab"),
            Role.TabPanel => (39, "panel"),
            Role.ProgressBar => (42, "progress bar"),
            Role.MenuBar => (34, "menu bar"),
            Role.CheckMenuItem => (8, "check menu item"),
            Role.Dialog => (16, "dialog"),
            Role.Alert => (2, "alert"),
            Role.Separator => (50, "separator"),
            Role.Tree => (65, "tree"),
            Role.TreeItem => (91, "tree item"),
            Role.Table => (55, "table"),
            Role.TableRow => (90, "table row"),
            Role.TableCell => (56, "table cell"),
            Role.ColumnHeader => (57, "table column header"),
            Role.Notification => (101, "notification"),
            Role.Status => (54, "status bar"),
            Role.ListItem => (32, "list item"),
            Role.Heading => (83, "heading"),
            Role.ToolBar => (63, "tool bar"),
            _ => (67, "unknown"),
        };
    }

    // AT-SPI state numbers.
    private const int Active = 1, Busy = 3, Checkable = 41, Checked = 4, Collapsed = 5, Editable = 7, Enabled = 8, Expandable = 9,
        Expanded = 10, Focusable = 11, Focused = 12, Horizontal = 14, Pressed = 20, Selectable = 22, Selected = 23, Sensitive = 24,
        Showing = 25, SingleLine = 26, Visible = 30, Indeterminate = 32, MultiLine = 17, IsDefault = 39, SelectableText = 38, HasPopup = 42, ReadOnly = 43, InvalidEntry = 36, Modal = 16;

    private ulong StatesOf(View v, int i)
    {
        if (i < 0) return 0;
        SemanticNode n = v.Nodes[i];
        ulong s = n.Is(SemanticState.Disabled) ? 0 : Bit(Enabled) | Bit(Sensitive);
        if (n.Is(SemanticState.Busy)) s |= Bit(Busy);
        if (n.Is(SemanticState.Invalid) && n.Role != Role.Image) s |= Bit(InvalidEntry);
        if (n.Is(SemanticState.Visible)) s |= Bit(Visible) | Bit(Showing);
        if (n.Is(SemanticState.Focusable)) s |= Bit(Focusable);
        if (n.Is(SemanticState.Focused)) s |= Bit(Focused);
        if (n.Is(SemanticState.Pressed)) s |= Bit(Pressed);
        if (n.Is(SemanticState.SelectableText)) s |= Bit(SelectableText);
        if (n.Is(SemanticState.Default)) s |= Bit(IsDefault);
        switch (n.Role)
        {
            case Role.Window:
                s |= Bit(Visible) | Bit(Showing);
                if (n.VisualId == ActiveFrameNow) s |= Bit(Active);
                break;
            case Role.Checkbox or Role.Switch or Role.RadioButton or Role.CheckMenuItem:
                s |= Bit(Checkable);
                if (n.Is(SemanticState.Checked)) s |= Bit(Checked);
                break;
            case Role.Tab or Role.Option or Role.TableRow or Role.TableCell when n.Role is not (Role.TableRow or Role.TableCell) || n.Is(SemanticState.Focusable):
                s |= Bit(Selectable);
                if (n.Is(SemanticState.Selected)) s |= Bit(Selected);
                break;
            case Role.TreeItem:
                s |= Bit(Selectable);
                if (n.Is(SemanticState.Selected)) s |= Bit(Selected);
                if (n.Is(SemanticState.Expandable)) s |= Bit(Expandable) | Bit(n.Is(SemanticState.Expanded) ? Expanded : Collapsed);
                break;
            case Role.Button when n.Is(SemanticState.Expandable): // an expander's header
                s |= Bit(Expandable) | Bit(n.Is(SemanticState.Expanded) ? Expanded : Collapsed);
                break;
            case Role.ComboBox:
            case Role.MenuItem when n.Is(SemanticState.Expandable):
                s |= Bit(Expandable) | Bit(HasPopup) | Bit(n.Is(SemanticState.Expanded) ? Expanded : Collapsed);
                break;
            case Role.ProgressBar:
                s |= Bit(ReadOnly) | Bit(Horizontal);
                if (n.Value == null) s |= Bit(Indeterminate);
                break;
            case Role.TextField or Role.SpinButton or Role.PasswordText:
                s |= Bit(Editable) | Bit(n.MultiLine ? MultiLine : SingleLine) | Bit(SelectableText);
                break;
            case Role.Slider:
                s |= Bit(Horizontal);
                break;
        }
        // An app's own control says these itself (Checked(null), Expanded, Selected).
        if (n.Is(SemanticState.Mixed)) s |= Bit(Checkable) | Bit(Indeterminate);
        if (n.Is(SemanticState.Expandable)) s |= Bit(Expandable) | Bit(n.Is(SemanticState.Expanded) ? Expanded : Collapsed);
        if (n.Is(SemanticState.Selected)) s |= Bit(Selectable) | Bit(Selected);
        if (n.Is(SemanticState.Modal)) s |= Bit(Modal);
        return s;
    }

    private static ulong Bit(int state) => 1UL << state;

    // Editable single-line text: a text field, a number field's text, a password.
    private static bool IsEntry(Role role) => role is Role.TextField or Role.SpinButton or Role.PasswordText;

    // A node's actions: the one a click does, then expand and collapse for an expandable one, or increment and
    // decrement for a slider.
    private static int ActionCount(View v, int i)
    {
        if (i < 0) return 0;
        SemanticNode n = v.Nodes[i];
        int count = PrimaryAction(n) != null ? 1 : 0;
        if (n.Is(SemanticState.Expandable) && n.Role is not (Role.ComboBox or Role.TreeItem)) count += 2;
        if (n.Role == Role.Slider) count += 2;
        return count;
    }

    private static string? ActionAt(View v, int i, int k)
    {
        if (i < 0 || k < 0) return null;
        SemanticNode n = v.Nodes[i];
        string? primary = PrimaryAction(n);
        if (primary != null)
        {
            if (k == 0) return primary;
            k--;
        }
        if (n.Is(SemanticState.Expandable) && n.Role is not (Role.ComboBox or Role.TreeItem))
        {
            if (k < 2) return k == 0 ? "expand" : "collapse";
            k -= 2;
        }
        if (n.Role == Role.Slider && k < 2) return k == 0 ? "increment" : "decrement";
        return null;
    }

    private static string? PrimaryAction(SemanticNode n) => n.Role switch
    {
        Role.Checkbox or Role.Switch => "toggle",
        Role.Button or Role.MenuItem or Role.RadioButton or Role.Tab or Role.Option or Role.TreeItem => "click",
        Role.TableRow or Role.ColumnHeader or Role.TableCell when n.Is(SemanticState.Focusable) => "click", // not a header row, nor a fixed title; a calendar day
        Role.CheckMenuItem => "toggle",
        Role.ComboBox => "press",
        Role.Link => "jump",
        _ => null,
    };

    // The window is named after the app (its title) unless it has a label.
    private string NameOf(SemanticNode? n) => n == null || (n.Role == Role.Window && n.Name.Length == 0) ? _appName : n.Name;

    private static string TextOf(SemanticNode n) => n.Role is Role.TextField or Role.SpinButton or Role.PasswordText or Role.ComboBox ? n.Value ?? "" : n.Name;

    // Accessible -------------------------------------------------------------------------------------

    private nint HandleAccessible(nint msg, View v, int i, string member)
    {
        switch (member)
        {
            case "GetChildren":
            {
                nint reply = NewReply(msg);
                _w.Open(DBus.TypeArray, "(so)");
                for (int k = 0, count = v.ChildCount(i); k < count; k++) WriteRef(v, v.Child(i, k));
                _w.Close();
                return reply;
            }
            case "GetChildAtIndex":
            {
                int k = _r.Int32();
                nint reply = NewReply(msg);
                WriteRef(v, v.Child(i, k));
                return reply;
            }
            case "GetIndexInParent": return IntReply(msg, i < 0 ? -1 : v.IndexInParent[i]);
            case "GetRole":
            {
                nint reply = NewReply(msg);
                _w.UInt32(RoleOf(v, i).Role);
                return reply;
            }
            case "GetRoleName" or "GetLocalizedRoleName": return StringReply(msg, RoleOf(v, i).Name);
            case "GetState":
            {
                ulong s = StatesOf(v, i);
                nint reply = NewReply(msg);
                _w.Open(DBus.TypeArray, "u");
                _w.UInt32((uint)s);
                _w.UInt32((uint)(s >> 32));
                _w.Close();
                return reply;
            }
            case "GetAttributes":
            {
                nint reply = NewReply(msg);
                _w.Open(DBus.TypeArray, "{ss}");
                _w.Open(DBus.TypeDictEntry);
                _w.String("toolkit");
                _w.String("gpu-cs");
                _w.Close();
                if (i >= 0 && v.Nodes[i].Key is int key)
                {
                    _w.Open(DBus.TypeDictEntry);
                    _w.String("id");
                    _w.String(key.ToString(CultureInfo.InvariantCulture));
                    _w.Close();
                }
                if (i >= 0 && v.Nodes[i].Level > 0)
                {
                    _w.Open(DBus.TypeDictEntry);
                    _w.String("level");
                    _w.String(v.Nodes[i].Level.ToString(CultureInfo.InvariantCulture));
                    _w.Close();
                }
                _w.Close();
                return reply;
            }
            case "GetApplication":
            {
                nint reply = NewReply(msg);
                _w.Reference(_bus, RootPath);
                return reply;
            }
            case "GetInterfaces":
            {
                Ifaces has = InterfacesOf(v, i);
                nint reply = NewReply(msg);
                _w.Open(DBus.TypeArray, "s");
                foreach (string name in (ReadOnlySpan<string>)[Accessible, Application, Component, ActionIface, ValueIface, TextIface, EditableText, Hypertext, Hyperlink])
                    if (Has(has, name)) _w.String(name);
                _w.Close();
                return reply;
            }
            case "GetRelationSet":
            {
                nint reply = NewReply(msg);
                _w.Open(DBus.TypeArray, "(ua(so))");
                if (i >= 0) WriteRelations(v, i);
                _w.Close();
                return reply;
            }
            default: return 0;
        }
    }

    // AT-SPI relation types.
    private const uint LabelFor = 1, LabelledBy = 2, DescriptionFor = 17, DescribedBy = 18;

    /// <summary>LabelledBy() and DescribedBy() both ways: this node's targets, and the nodes that point at it.</summary>
    private void WriteRelations(View v, int i)
    {
        SemanticNode n = v.Nodes[i];
        Relation(v, LabelledBy, n.LabelledBy);
        Relation(v, DescribedBy, n.DescribedBy);
        Reverse(v, LabelFor, n.VisualId, static x => x.LabelledBy);
        Reverse(v, DescriptionFor, n.VisualId, static x => x.DescribedBy);
    }

    private void Relation(View v, uint type, int visualId)
    {
        if (visualId == 0 || !v.Index.TryGetValue(visualId, out int target)) return; // not in the tree (a decoration)
        _w.Open(DBus.TypeStruct, null);
        _w.UInt32(type);
        _w.Open(DBus.TypeArray, "(so)");
        WriteRef(v, target);
        _w.Close();
        _w.Close();
    }

    private void Reverse(View v, uint type, int visualId, Func<SemanticNode, int> points)
    {
        bool open = false;
        for (int k = 0; k < v.Nodes.Count; k++)
        {
            if (points(v.Nodes[k]) != visualId) continue;
            if (!open)
            {
                _w.Open(DBus.TypeStruct, null);
                _w.UInt32(type);
                _w.Open(DBus.TypeArray, "(so)");
                open = true;
            }
            WriteRef(v, k);
        }
        if (open)
        {
            _w.Close();
            _w.Close();
        }
    }

    // Properties -------------------------------------------------------------------------------------

    private static readonly Dictionary<string, string[]> PropertyNames = new()
    {
        [Accessible] = ["Name", "Description", "Parent", "ChildCount", "Locale", "AccessibleId", "HelpText"],
        [Application] = ["ToolkitName", "Version", "ToolkitVersion", "AtspiVersion", "InterfaceVersion", "Id"],
        [ValueIface] = ["MinimumValue", "MaximumValue", "MinimumIncrement", "CurrentValue", "Text"],
        [TextIface] = ["CharacterCount", "CaretOffset"],
        [ActionIface] = ["NActions"],
        [Component] = [],
        [EditableText] = [],
        [Hypertext] = [],
        [Hyperlink] = ["NAnchors", "StartIndex", "EndIndex"],
    };

    private nint PropertyGet(nint msg, View v, int i, string iface, string name)
    {
        nint reply = NewReply(msg);
        if (!WriteProperty(v, i, iface, name))
        {
            DBus.dbus_message_unref(reply);
            throw new DBusErrorException("org.freedesktop.DBus.Error.UnknownProperty", $"no property {iface}.{name}");
        }
        return reply;
    }

    private nint PropertyGetAll(nint msg, View v, int i, string iface)
    {
        nint reply = NewReply(msg);
        _w.Open(DBus.TypeArray, "{sv}");
        if (PropertyNames.TryGetValue(iface, out string[]? names))
            foreach (string name in names)
            {
                _w.Open(DBus.TypeDictEntry);
                _w.String(name);
                WriteProperty(v, i, iface, name);
                _w.Close();
            }
        _w.Close();
        return reply;
    }

    private bool WriteProperty(View v, int i, string iface, string name)
    {
        SemanticNode? n = i >= 0 ? v.Nodes[i] : null;
        switch (iface, name)
        {
            case (Accessible, "Name"): _w.VariantString(NameOf(n)); return true;
            case (Accessible, "Description"): _w.VariantString(n?.Description ?? ""); return true;
            case (Accessible, "HelpText"): _w.VariantString(""); return true;
            case (Accessible, "Locale"): _w.VariantString(Locale); return true;
            case (Accessible, "AccessibleId"): _w.VariantString(n?.Key is int key ? key.ToString(CultureInfo.InvariantCulture) : ""); return true;
            case (Accessible, "ChildCount"): _w.VariantInt32(v.ChildCount(i)); return true;
            case (Accessible, "Parent"):
                if (n == null) _w.VariantReference(_desktopBus, _desktopPath);
                else _w.VariantReference(_bus, n.Parent < 0 ? RootPath : PathOf(v, n.Parent));
                return true;
            case (Application, "ToolkitName"): _w.VariantString("gpu-cs"); return true;
            case (Application, "Version" or "ToolkitVersion"): _w.VariantString(typeof(AtSpiBridge).Assembly.GetName().Version?.ToString() ?? "0"); return true;
            case (Application, "AtspiVersion"): _w.VariantString("2.1"); return true;
            case (Application, "InterfaceVersion"): _w.VariantUInt32(0); return true;
            case (Application, "Id"): _w.VariantInt32(_applicationId); return true;
            case (ValueIface, "MinimumValue"): _w.VariantDouble(n!.Min); return true;
            case (ValueIface, "MaximumValue"): _w.VariantDouble(n!.Max); return true;
            case (ValueIface, "MinimumIncrement"): _w.VariantDouble(n!.Step); return true;
            case (ValueIface, "CurrentValue"):
                _w.VariantDouble(!double.IsNaN(n!.Number) ? n.Number : double.TryParse(n.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : 0);
                return true;
            case (ValueIface, "Text"): _w.VariantString(n!.Value ?? ""); return true;
            case (TextIface, "CharacterCount"): _w.VariantInt32(CodePoints(TextOf(n!), int.MaxValue)); return true;
            case (TextIface, "CaretOffset"): _w.VariantInt32(n!.Caret < 0 ? 0 : CodePoints(TextOf(n), n.Caret)); return true;
            case (ActionIface, "NActions"): _w.VariantInt32(ActionCount(v, i)); return true;
            case (Hyperlink, "NAnchors"): _w.Open(DBus.TypeVariant, "n"); _w.Int16(1); _w.Close(); return true;
            case (Hyperlink, "StartIndex"): _w.VariantInt32(LinkRange(v, i).Start); return true;
            case (Hyperlink, "EndIndex"): _w.VariantInt32(LinkRange(v, i).End); return true;
            default: return false;
        }
    }

    private nint PropertySet(nint msg, View v, int i, string iface, string name)
    {
        _r.Enter(); // the variant
        switch (iface, name)
        {
            case (Application, "Id"):
                _applicationId = _r.Int32();
                break;
            case (ValueIface, "CurrentValue"):
                // Refused (a disabled slider) is still a plain reply: libatspi aborts on an error reply to a
                // property Set (it unrefs a null reply), which would take the screen reader down with it.
                _actions?.SetValue(v.Nodes[i].VisualId, _r.Double());
                _view = null;
                break;
            default:
                throw new DBusErrorException("org.freedesktop.DBus.Error.PropertyReadOnly", $"{iface}.{name} can't be set");
        }
        return NewReply(msg);
    }

    // Component --------------------------------------------------------------------------------------

    private (int X, int Y, int W, int H) Extents(View v, int i, uint coords)
    {
        RectF b = v.Nodes[i].Bounds;
        float x = b.X, y = b.Y;
        if (coords == 0)
        {
            (int X, int Y) origin = _frames?.FrameOrigin(v.Nodes[v.RootOf(i)].VisualId) ?? WindowOrigin;
            x += origin.X;
            y += origin.Y;
        }
        else if (coords == 2 && v.Nodes[i].Parent >= 0) { x -= v.Nodes[v.Nodes[i].Parent].Bounds.X; y -= v.Nodes[v.Nodes[i].Parent].Bounds.Y; }
        return ((int)MathF.Round(x), (int)MathF.Round(y), (int)MathF.Round(b.Width), (int)MathF.Round(b.Height));
    }

    private nint HandleComponent(nint msg, View v, int i, string member)
    {
        switch (member)
        {
            case "GetExtents":
            {
                var e = Extents(v, i, _r.UInt32());
                nint reply = NewReply(msg);
                _w.Open(DBus.TypeStruct);
                _w.Int32(e.X); _w.Int32(e.Y); _w.Int32(e.W); _w.Int32(e.H);
                _w.Close();
                return reply;
            }
            case "GetPosition":
            {
                var e = Extents(v, i, _r.UInt32());
                nint reply = NewReply(msg);
                _w.Int32(e.X); _w.Int32(e.Y);
                return reply;
            }
            case "GetSize":
            {
                var e = Extents(v, i, 1);
                nint reply = NewReply(msg);
                _w.Int32(e.W); _w.Int32(e.H);
                return reply;
            }
            case "Contains":
            {
                int x = _r.Int32(), y = _r.Int32();
                var e = Extents(v, i, _r.UInt32());
                return BoolReply(msg, x >= e.X && y >= e.Y && x < e.X + e.W && y < e.Y + e.H);
            }
            case "GetAccessibleAtPoint":
            {
                int x = _r.Int32(), y = _r.Int32();
                uint coords = _r.UInt32();
                int hit = -2;
                for (int k = i + 1; k < v.Nodes.Count; k++)
                {
                    if (!IsInside(v, k, i)) break; // pre-order: the subtree ends at the first non-descendant
                    if (!v.Nodes[k].Is(SemanticState.Visible)) continue;
                    var e = Extents(v, k, coords);
                    if (x >= e.X && y >= e.Y && x < e.X + e.W && y < e.Y + e.H) hit = k; // deepest, topmost last
                }
                nint reply = NewReply(msg);
                WriteRef(v, hit);
                return reply;
            }
            case "GetLayer":
            {
                nint reply = NewReply(msg);
                _w.UInt32(v.Nodes[i].Role switch { Role.Window => 7u, Role.Popup or Role.Menu or Role.Tooltip or Role.Dialog or Role.Alert => 5u, _ => 3u });
                return reply;
            }
            case "GetMDIZOrder":
            {
                nint reply = NewReply(msg);
                _w.Int16(0);
                return reply;
            }
            case "GetAlpha":
            {
                nint reply = NewReply(msg);
                _w.Double(v.Nodes[i].Opacity);
                return reply;
            }
            case "GrabFocus":
            {
                bool ok = _actions?.Focus(v.Nodes[i].VisualId) ?? false;
                _view = null;
                return BoolReply(msg, ok);
            }
            case "ScrollTo":
            {
                bool ok = _actions?.ScrollIntoView(v.Nodes[i].VisualId) ?? false;
                _view = null;
                return BoolReply(msg, ok);
            }
            case "SetExtents" or "SetPosition" or "SetSize" or "ScrollToPoint": return BoolReply(msg, false);
            default: return 0;
        }
    }

    private static bool IsInside(View v, int k, int ancestor)
    {
        if (ancestor < 0) return true;
        for (int p = v.Nodes[k].Parent; p >= 0; p = v.Nodes[p].Parent)
            if (p == ancestor) return true;
        return false;
    }

    // Action -----------------------------------------------------------------------------------------

    private nint HandleAction(nint msg, View v, int i, string member)
    {
        // ATK's "mnemonic;sequence;accelerator" form, which Orca splits on ';' to speak the accelerator.
        KeyChord chord = v.Nodes[i].Shortcut;
        string binding = chord.IsNone ? "" : ";;" + chord.ToAccelerator();
        bool primary = PrimaryAction(v.Nodes[i]) != null;
        switch (member)
        {
            case "GetActions":
            {
                nint reply = NewReply(msg);
                _w.Open(DBus.TypeArray, "(sss)");
                for (int k = 0, count = ActionCount(v, i); k < count; k++)
                {
                    _w.Open(DBus.TypeStruct);
                    _w.String(ActionAt(v, i, k)!); _w.String(""); _w.String(k == 0 && primary ? binding : "");
                    _w.Close();
                }
                _w.Close();
                return reply;
            }
            case "GetName" or "GetLocalizedName": return StringReply(msg, ActionAt(v, i, _r.Int32()) ?? "");
            case "GetKeyBinding": return StringReply(msg, _r.Int32() == 0 && primary ? binding : "");
            case "GetDescription": _r.Int32(); return StringReply(msg, "");
            case "DoAction":
            {
                int id = v.Nodes[i].VisualId;
                bool ok = ActionAt(v, i, _r.Int32()) switch
                {
                    null => false,
                    "expand" => _actions?.Expand(id, true) ?? false,
                    "collapse" => _actions?.Expand(id, false) ?? false,
                    "increment" => _actions?.Step(id, 1) ?? false,
                    "decrement" => _actions?.Step(id, -1) ?? false,
                    _ => _actions?.Activate(id) ?? false,
                };
                _view = null;
                return BoolReply(msg, ok);
            }
            default: return 0;
        }
    }

    // Hypertext and hyperlinks -------------------------------------------------------------------------
    // A paragraph's links are its children; each is its own hyperlink (anchor 0 is the link object itself).

    private static int LinkCount(View v, int i)
    {
        int count = 0;
        for (int k = 0, n = v.ChildCount(i); k < n; k++)
            if (v.Nodes[v.Child(i, k)].Role == Role.Link) count++;
        return count;
    }

    private static int LinkAt(View v, int i, int index)
    {
        for (int k = 0, n = v.ChildCount(i), seen = 0; k < n; k++)
        {
            int c = v.Child(i, k);
            if (v.Nodes[c].Role != Role.Link) continue;
            if (seen++ == index) return c;
        }
        return -2;
    }

    /// <summary>A link's characters in its paragraph's text, in code points.</summary>
    private static (int Start, int End) LinkRange(View v, int i)
    {
        SemanticNode n = v.Nodes[i];
        if (n.Parent < 0 || n.LinkStart < 0) return (0, 0);
        string s = TextOf(v.Nodes[n.Parent]);
        return (CodePoints(s, n.LinkStart), CodePoints(s, n.LinkEnd));
    }

    private nint HandleHypertext(nint msg, View v, int i, string member)
    {
        switch (member)
        {
            case "GetNLinks": return IntReply(msg, LinkCount(v, i));
            case "GetLink":
            {
                int link = LinkAt(v, i, _r.Int32());
                nint reply = NewReply(msg);
                if (link < 0) WriteRef(v, -2);
                else _w.Reference(_bus, HyperlinkPrefix + v.Nodes[link].VisualId.ToString(CultureInfo.InvariantCulture));
                return reply;
            }
            case "GetLinkIndex":
            {
                int at = _r.Int32();
                for (int k = 0, count = LinkCount(v, i); k < count; k++)
                {
                    (int start, int end) = LinkRange(v, LinkAt(v, i, k));
                    if (at >= start && at < end) return IntReply(msg, k);
                }
                return IntReply(msg, -1);
            }
            default: return 0;
        }
    }

    private nint HandleHyperlink(nint msg, View v, int i, string member)
    {
        switch (member)
        {
            case "GetObject":
            {
                int anchor = _r.Int32();
                nint reply = NewReply(msg);
                WriteRef(v, anchor == 0 ? i : -2);
                return reply;
            }
            case "GetURI": _r.Int32(); return StringReply(msg, v.Nodes[i].Uri ?? "");
            case "IsValid": return BoolReply(msg, true);
            default: return 0;
        }
    }

    // Text -------------------------------------------------------------------------------------------
    // Offsets are in characters (code points), as AT-SPI counts them; the editor indexes UTF-16.

    internal static int CodePoints(string s, int utf16End)
    {
        int end = Math.Min(utf16End, s.Length), count = 0;
        for (int k = 0; k < end; k++)
            if (!char.IsLowSurrogate(s[k]) || k == 0 || !char.IsHighSurrogate(s[k - 1])) count++;
        return count;
    }

    internal static int Utf16(string s, int codePoint)
    {
        if (codePoint <= 0) return 0;
        int count = 0;
        for (int k = 0; k < s.Length; k++)
        {
            if (char.IsLowSurrogate(s[k]) && k > 0 && char.IsHighSurrogate(s[k - 1])) continue;
            if (count == codePoint) return k;
            count++;
        }
        return s.Length;
    }

    private static bool IsWordChar(string s, int u16) => u16 < s.Length && (char.IsLetterOrDigit(s[u16]) || char.IsSurrogate(s[u16]) || s[u16] is '_' or '\'');

    // Word at a UTF-16 index: [start, end) of the word containing it, or the next one after it.
    private static (int Start, int End) WordAround(string s, int at)
    {
        int start = Math.Clamp(at, 0, s.Length);
        if (!IsWordChar(s, start) && start > 0 && IsWordChar(s, start - 1)) start--;
        while (start < s.Length && !IsWordChar(s, start)) start++;
        while (start > 0 && IsWordChar(s, start - 1)) start--;
        int end = start;
        while (end < s.Length && IsWordChar(s, end)) end++;
        return (start, end);
    }

    // AT-SPI text boundaries: CHAR 0, WORD_START 1, WORD_END 2, SENTENCE_START 3, SENTENCE_END 4, LINE_START 5, LINE_END 6.
    // which: -1 before, 0 at, +1 after. Single-line text: sentences and lines are the whole text.
    private static (int Start, int End) Boundary(string s, int at, uint type, int which)
    {
        int len = s.Length;
        at = Math.Clamp(at, 0, len);
        switch (type)
        {
            case 0:
            {
                int k = which switch { -1 => Prev(s, at), 1 => Next(s, at), _ => at };
                if (which == -1 && at == 0) return (0, 0);
                return k >= len ? (len, len) : (k, Next(s, k));
            }
            case 1 or 2:
            {
                (int ws, int we) = WordAround(s, at);
                if (which == -1)
                {
                    if (ws == 0) return (0, 0);
                    (ws, we) = WordAround(s, PrevWordEnd(s, ws));
                }
                else if (which == 1)
                {
                    if (we >= len) return (len, len);
                    (ws, we) = WordAround(s, we);
                    if (ws >= len) return (len, len);
                }
                // WORD_START runs from a word's start to the next word's start; WORD_END from the last word's end to this one's.
                if (type == 1) { int next = WordAround(s, we).Start; return (ws, next > we ? next : we); }
                int prevEnd = ws;
                while (prevEnd > 0 && !IsWordChar(s, prevEnd - 1)) prevEnd--;
                return (prevEnd, we);
            }
            default:
                return which == 0 ? (0, len) : which < 0 ? (0, 0) : (len, len);
        }
    }

    private static int PrevWordEnd(string s, int at)
    {
        int k = at;
        while (k > 0 && !IsWordChar(s, k - 1)) k--;
        return Math.Max(0, k - 1);
    }

    private static int Next(string s, int k) => k >= s.Length ? s.Length : k + (char.IsHighSurrogate(s[k]) && k + 1 < s.Length ? 2 : 1);
    private static int Prev(string s, int k) => k <= 0 ? 0 : k - (k >= 2 && char.IsLowSurrogate(s[k - 1]) && char.IsHighSurrogate(s[k - 2]) ? 2 : 1);

    private nint TextRangeReply(nint msg, string s, int start, int end)
    {
        nint reply = NewReply(msg);
        _w.String(s[start..end]);
        _w.Int32(CodePoints(s, start));
        _w.Int32(CodePoints(s, end));
        return reply;
    }

    private nint HandleText(nint msg, View v, int i, string member)
    {
        SemanticNode n = v.Nodes[i];
        string s = TextOf(n);
        int id = n.VisualId;
        switch (member)
        {
            case "GetText":
            {
                int a = Utf16(s, _r.Int32()), end = _r.Int32();
                int b = end < 0 ? s.Length : Utf16(s, end);
                return StringReply(msg, b > a ? s[a..b] : "");
            }
            case "GetCharacterAtOffset":
            {
                int a = Utf16(s, _r.Int32());
                return IntReply(msg, a < s.Length ? char.ConvertToUtf32(s, a) : 0);
            }
            case "GetTextAtOffset" or "GetTextBeforeOffset" or "GetTextAfterOffset":
            {
                int at = Utf16(s, _r.Int32());
                uint type = _r.UInt32();
                int which = member == "GetTextAtOffset" ? 0 : member == "GetTextBeforeOffset" ? -1 : 1;
                (int a, int b) = Boundary(s, at, type, which);
                return TextRangeReply(msg, s, a, b);
            }
            case "GetStringAtOffset":
            {
                // Granularity: CHAR 0, WORD 1, SENTENCE 2, LINE 3, PARAGRAPH 4.
                int at = Utf16(s, _r.Int32());
                uint granularity = _r.UInt32();
                (int a, int b) = granularity switch
                {
                    0 => at >= s.Length ? (s.Length, s.Length) : (at, Next(s, at)),
                    1 => WordAround(s, at),
                    _ => (0, s.Length),
                };
                return TextRangeReply(msg, s, a, b);
            }
            case "SetCaretOffset":
            {
                int at = Utf16(s, _r.Int32());
                bool ok = IsEntry(n.Role) && (_actions?.Select(id, at, at) ?? false);
                _view = null;
                return BoolReply(msg, ok);
            }
            case "GetNSelections": return IntReply(msg, n.Caret >= 0 && n.Caret != n.Anchor ? 1 : 0);
            case "GetSelection":
            {
                _r.Int32();
                int a = Math.Min(n.Caret, n.Anchor), b = Math.Max(n.Caret, n.Anchor);
                nint reply = NewReply(msg);
                _w.Int32(a < 0 || a == b ? 0 : CodePoints(s, a));
                _w.Int32(a < 0 || a == b ? 0 : CodePoints(s, b));
                return reply;
            }
            case "AddSelection" or "SetSelection":
            {
                if (member == "SetSelection") _r.Int32();
                int a = Utf16(s, _r.Int32()), b = Utf16(s, _r.Int32());
                bool ok = IsEntry(n.Role) && (_actions?.Select(id, a, b) ?? false);
                _view = null;
                return BoolReply(msg, ok);
            }
            case "RemoveSelection":
            {
                bool ok = IsEntry(n.Role) && n.Caret >= 0 && (_actions?.Select(id, n.Caret, n.Caret) ?? false);
                _view = null;
                return BoolReply(msg, ok);
            }
            case "GetAttributeValue":
            {
                int at = Utf16(s, _r.Int32());
                string attribute = _r.String();
                (RichMark marks, bool wrong, _, _) = RunAt(n, s, at);
                foreach ((string key, string value) in AttributesOf(marks, wrong))
                    if (key == attribute) return StringReply(msg, value);
                return StringReply(msg, "");
            }
            case "GetAttributes" or "GetAttributeRun":
            {
                // The run of equal formatting around the offset (defaults aren't repeated).
                int at = Utf16(s, _r.Int32());
                (RichMark marks, bool wrong, int a, int b) = RunAt(n, s, at);
                nint reply = NewReply(msg);
                WriteAttributes(marks, wrong);
                _w.Int32(CodePoints(s, a));
                _w.Int32(CodePoints(s, b));
                return reply;
            }
            case "GetDefaultAttributes" or "GetDefaultAttributeSet":
            {
                nint reply = NewReply(msg);
                _w.EmptyArray("{ss}");
                return reply;
            }
            case "GetCharacterExtents" or "GetRangeExtents":
            {
                // The element's box: per-character boxes aren't exposed yet.
                _r.Int32();
                if (member == "GetRangeExtents") _r.Int32();
                var e = Extents(v, i, _r.UInt32());
                nint reply = NewReply(msg);
                if (member == "GetRangeExtents") _w.Open(DBus.TypeStruct);
                _w.Int32(e.X); _w.Int32(e.Y); _w.Int32(e.W); _w.Int32(e.H);
                if (member == "GetRangeExtents") _w.Close();
                return reply;
            }
            case "GetOffsetAtPoint": return IntReply(msg, -1);
            case "GetBoundedRanges":
            {
                nint reply = NewReply(msg);
                _w.EmptyArray("(iisv)");
                return reply;
            }
            case "ScrollSubstringTo" or "ScrollSubstringToPoint": return BoolReply(msg, false);
            default: return 0;
        }
    }

    // The formatted run holding a UTF-16 offset, or the plain stretch between runs (rich-text editors, and fields
    // with misspelled words).
    private static (RichMark Marks, bool Misspelled, int Start, int End) RunAt(SemanticNode n, string s, int at)
    {
        if (n.TextRuns is not { } runs) return (RichMark.None, false, 0, s.Length);
        int start = 0;
        foreach (TextAttributeRun run in runs)
        {
            if (at < run.Start) return (RichMark.None, false, start, run.Start);
            if (at < run.End) return (run.Marks, run.Misspelled, run.Start, run.End);
            start = run.End;
        }
        return (RichMark.None, false, start, s.Length);
    }

    // AT-SPI's text attribute names, as GTK and browsers give them.
    private static List<(string, string)> AttributesOf(RichMark marks, bool misspelled)
    {
        var list = new List<(string, string)>(4);
        if (misspelled) list.Add(("invalid", "spelling"));
        if ((marks & RichMark.Bold) != 0) list.Add(("weight", "700"));
        if ((marks & RichMark.Italic) != 0) list.Add(("style", "italic"));
        if ((marks & (RichMark.Underline | RichMark.Link)) != 0) list.Add(("underline", "single"));
        if ((marks & RichMark.Strikethrough) != 0) list.Add(("strikethrough", "true"));
        if ((marks & RichMark.Code) != 0) list.Add(("family-name", "monospace"));
        return list;
    }

    private void WriteAttributes(RichMark marks, bool misspelled)
    {
        List<(string, string)> attributes = AttributesOf(marks, misspelled);
        if (attributes.Count == 0) { _w.EmptyArray("{ss}"); return; }
        _w.Open(DBus.TypeArray, "{ss}");
        foreach ((string key, string value) in attributes)
        {
            _w.Open(DBus.TypeDictEntry);
            _w.String(key);
            _w.String(value);
            _w.Close();
        }
        _w.Close();
    }

    private nint HandleEditable(nint msg, View v, int i, string member)
    {
        SemanticNode n = v.Nodes[i];
        string s = n.Value ?? "";
        string? result = null;
        switch (member)
        {
            case "SetTextContents": result = _r.String(); break;
            case "InsertText":
            {
                int at = Utf16(s, _r.Int32());
                string text = _r.String();
                int length = _r.Int32();
                if (length >= 0 && length < CodePoints(text, text.Length)) text = text[..Utf16(text, length)];
                if (_actions?.ReplaceText(n.VisualId, at, at, text) == true) { _view = null; return BoolReply(msg, true); }
                result = s[..at] + text + s[at..];
                break;
            }
            case "DeleteText":
            {
                int a = Utf16(s, _r.Int32()), b = Utf16(s, _r.Int32());
                if (b > a && _actions?.ReplaceText(n.VisualId, a, b, "") == true) { _view = null; return BoolReply(msg, true); }
                if (b > a) result = s[..a] + s[b..];
                else return BoolReply(msg, false);
                break;
            }
            case "CopyText": return NewReply(msg);
            case "CutText" or "PasteText": return BoolReply(msg, false);
            default: return 0;
        }
        bool ok = _actions?.SetText(n.VisualId, result) ?? false;
        _view = null;
        return BoolReply(msg, ok);
    }

    // Events -----------------------------------------------------------------------------------------

    private void Emit(string path, string iface, string member, string detail, int a, int b, char variant, object? value)
    {
        byte* p = DBus.Utf8(path), i = DBus.Utf8(iface), m = DBus.Utf8(member);
        nint sig = DBus.dbus_message_new_signal(p, i, m);
        DBus.Free(p); DBus.Free(i); DBus.Free(m);
        _w.Begin(sig);
        _w.String(detail);
        _w.Int32(a);
        _w.Int32(b);
        switch (variant)
        {
            case 's': _w.VariantString((string)value!); break;
            case 'd': _w.VariantDouble((double)value!); break;
            case 'r': { var (bus, path2) = ((string, string))value!; _w.VariantReference(bus, path2); break; }
            default: _w.VariantInt32(0); break;
        }
        _w.EmptyArray("{sv}");
        DBus.dbus_connection_send(_connection, sig, null);
        DBus.dbus_message_unref(sig);
        EventsSent++;
        if (_trace) Console.Error.WriteLine($"[gpu-cs] accessibility: event {member}:{detail} {a} {b} on {path}");
    }

    private void State(View v, int i, string state, bool on) =>
        Emit(PathOf(v, i), EventObject, "StateChanged", state, on ? 1 : 0, 0, 'i', null);

    private void AnnounceActive()
    {
        View v = _published ?? BuildView();
        int now = ActiveFrameNow, before = _activeFrameSent;
        _activeFrameSent = now;
        if (v.Nodes.Count == 0) return;
        if (v.Index.TryGetValue(before, out int was) && before != now) WindowActivation(v, was, false);
        else if (before == int.MinValue && now < 0) WindowActivation(v, 0, false); // a newcomer learns no window is active
        if (now >= 0 && v.Index.TryGetValue(now, out int active)) WindowActivation(v, active, true);
    }

    private void WindowActivation(View v, int i, bool active)
    {
        Emit(PathOf(v, i), "org.a11y.atspi.Event.Window", active ? "Activate" : "Deactivate", "", 0, 0, 's', NameOf(v.Nodes[i]));
        State(v, i, "active", active);
    }

    // Everything that differs between two reads of the tree, as the events a screen reader follows.
    private void Announce(View old, View now)
    {
        // Removed and added subtrees, reported at their top (a closed menu is one removal, not one per item).
        for (int j = 0; j < old.Nodes.Count; j++)
        {
            SemanticNode o = old.Nodes[j];
            if (now.Index.ContainsKey(o.VisualId)) continue;
            if (o.Parent < 0)
            {
                // A window closed.
                Emit(RootPath, EventObject, "ChildrenChanged", "remove", old.IndexInParent[j], 0, 'r', (_bus, PathOf(old, j)));
                continue;
            }
            if (!now.Index.ContainsKey(old.Nodes[o.Parent].VisualId)) continue;
            Emit(PathOf(now, now.Index[old.Nodes[o.Parent].VisualId]), EventObject, "ChildrenChanged", "remove",
                old.IndexInParent[j], 0, 'r', (_bus, PathOf(old, j)));
        }
        for (int k = 0; k < now.Nodes.Count; k++)
        {
            SemanticNode n = now.Nodes[k];
            if (old.Index.ContainsKey(n.VisualId)) continue;
            if (n.Parent < 0)
            {
                // A window opened.
                Emit(RootPath, EventObject, "ChildrenChanged", "add", now.IndexInParent[k], 0, 'r', (_bus, PathOf(now, k)));
                continue;
            }
            if (old.Index.ContainsKey(now.Nodes[n.Parent].VisualId))
                Emit(PathOf(now, n.Parent), EventObject, "ChildrenChanged", "add", now.IndexInParent[k], 0, 'r', (_bus, PathOf(now, k)));
            if (IsLive(now, k)) AnnounceLive(now, k);
        }

        // Focus.
        int oldFocus = old.Focused >= 0 ? old.Nodes[old.Focused].VisualId : -1;
        int newFocus = now.Focused >= 0 ? now.Nodes[now.Focused].VisualId : -1;
        if (oldFocus != newFocus)
        {
            if (oldFocus > 0 && now.Index.TryGetValue(oldFocus, out int was)) State(now, was, "focused", false);
            if (newFocus > 0) State(now, now.Focused, "focused", true);
        }

        // The suggestion the keyboard is on, in a combo box whose text keeps the focus: announced from the combo box.
        int oldActive = ActiveOption(old, out _), newActive = ActiveOption(now, out int combo);
        if (newActive >= 0 && (oldActive < 0 || old.Nodes[oldActive].VisualId != now.Nodes[newActive].VisualId))
            Emit(PathOf(now, combo), EventObject, "ActiveDescendantChanged", "", 0, 0, 'r', (_bus, PathOf(now, newActive)));

        // Changes to elements in both.
        for (int k = 0; k < now.Nodes.Count; k++)
        {
            SemanticNode n = now.Nodes[k];
            if (!old.Index.TryGetValue(n.VisualId, out int j)) continue;
            SemanticNode o = old.Nodes[j];
            if (ReferenceEquals(o, n) || o == n) continue;
            string path = PathOf(now, k);
            if (o.Name != n.Name) Emit(path, EventObject, "PropertyChange", "accessible-name", 0, 0, 's', NameOf(n));
            if (o.Description != n.Description) Emit(path, EventObject, "PropertyChange", "accessible-description", 0, 0, 's', n.Description);
            if (o.Is(SemanticState.Checked) != n.Is(SemanticState.Checked)) State(now, k, "checked", n.Is(SemanticState.Checked));
            if (o.Is(SemanticState.Selected) != n.Is(SemanticState.Selected)) State(now, k, "selected", n.Is(SemanticState.Selected));
            if (o.Is(SemanticState.Expanded) != n.Is(SemanticState.Expanded))
            {
                State(now, k, "expanded", n.Is(SemanticState.Expanded));
                State(now, k, "collapsed", !n.Is(SemanticState.Expanded));
            }
            if (o.Is(SemanticState.Visible) != n.Is(SemanticState.Visible)) State(now, k, "showing", n.Is(SemanticState.Visible));
            if (o.Is(SemanticState.Disabled) != n.Is(SemanticState.Disabled))
            {
                State(now, k, "enabled", !n.Is(SemanticState.Disabled));
                State(now, k, "sensitive", !n.Is(SemanticState.Disabled));
            }
            if (o.Is(SemanticState.Busy) != n.Is(SemanticState.Busy)) State(now, k, "busy", n.Is(SemanticState.Busy));
            if (o.Is(SemanticState.Invalid) != n.Is(SemanticState.Invalid)) State(now, k, "invalid-entry", n.Is(SemanticState.Invalid));
            if (n.Role is Role.Slider or Role.ProgressBar or Role.Separator or Role.SpinButton && o.Value != n.Value)
                Emit(path, EventObject, "PropertyChange", "accessible-value", 0, 0, 'd',
                    double.TryParse(n.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : 0.0);
            if (IsEntry(n.Role))
            {
                string a = o.Value ?? "", b = n.Value ?? "";
                if (a != b) AnnounceEdit(path, a, b);
                if (o.Caret != n.Caret || a != b)
                    if (n.Caret >= 0) Emit(path, EventObject, "TextCaretMoved", "", CodePoints(b, n.Caret), 0, 'i', null);
                if (o.Anchor != n.Anchor || (o.Caret != n.Caret && n.Caret != n.Anchor))
                    Emit(path, EventObject, "TextSelectionChanged", "", 0, 0, 'i', null);
            }
            else if (n.Role == Role.Text && (o.Anchor != n.Anchor || o.Caret != n.Caret))
                Emit(path, EventObject, "TextSelectionChanged", "", 0, 0, 'i', null);
        }
    }

    // The selected option inside the combo box that holds the focus (not on the option itself), or -1.
    private static int ActiveOption(View v, out int combo)
    {
        combo = -1;
        if (v.Focused < 0 || v.Nodes[v.Focused].Role == Role.Option) return -1;
        for (int a = v.Focused; a >= 0; a = v.Nodes[a].Parent)
            if (v.Nodes[a].Role == Role.ComboBox) { combo = a; break; }
        if (combo < 0) return -1;
        for (int k = combo + 1; k < v.Nodes.Count; k++)
        {
            if (v.Nodes[k].Role != Role.Option || !v.Nodes[k].Is(SemanticState.Selected)) continue;
            for (int a = v.Nodes[k].Parent; a >= 0; a = v.Nodes[a].Parent)
                if (a == combo) return k;
        }
        return -1;
    }

    // A toast, a banner, or an alert that doesn't take the focus (a message box does: its focus is what is read).
    private static bool IsLive(View v, int k)
    {
        Role role = v.Nodes[k].Role;
        if (role is Role.Notification or Role.Status) return true;
        if (role != Role.Alert) return false;
        for (int f = v.Focused; f >= 0; f = v.Nodes[f].Parent)
            if (f == k) return false;
        return true;
    }

    // Read out without moving the focus: "showing" (what Orca presents notifications and alerts on) and an
    // Announcement with the text, polite for a status, assertive for an alert.
    private void AnnounceLive(View v, int k)
    {
        SemanticNode n = v.Nodes[k];
        State(v, k, "showing", true);
        string text = n.Description.Length > 0 ? n.Name + ". " + n.Description : n.Name;
        if (text.Length > 0) Emit(PathOf(v, k), EventObject, "Announcement", "", n.Role == Role.Alert ? 2 : 1, 0, 's', text);
    }

    // A text change as one delete and one insert around the common prefix and suffix (typing one letter is one insert).
    private void AnnounceEdit(string path, string a, string b)
    {
        int prefix = 0, max = Math.Min(a.Length, b.Length);
        while (prefix < max && a[prefix] == b[prefix]) prefix++;
        if (prefix > 0 && char.IsHighSurrogate(a[prefix - 1])) prefix--;
        int suffix = 0;
        while (suffix < max - prefix && a[^(suffix + 1)] == b[^(suffix + 1)]) suffix++;
        if (suffix > 0 && char.IsLowSurrogate(a[^suffix])) suffix--;
        string removed = a[prefix..(a.Length - suffix)], inserted = b[prefix..(b.Length - suffix)];
        int at = CodePoints(a, prefix);
        if (removed.Length > 0) Emit(path, EventObject, "TextChanged", "delete", at, CodePoints(removed, removed.Length), 's', removed);
        if (inserted.Length > 0) Emit(path, EventObject, "TextChanged", "insert", at, CodePoints(inserted, inserted.Length), 's', inserted);
    }
}
