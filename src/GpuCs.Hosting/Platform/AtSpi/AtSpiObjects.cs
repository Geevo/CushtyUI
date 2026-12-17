using System.Globalization;
using System.Text;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Platform.AtSpi;

// The objects: requests from clients, answered from the semantic tree, and change events.
public sealed unsafe partial class AtSpiBridge
{
    private const string Accessible = "org.a11y.atspi.Accessible";
    private const string Application = "org.a11y.atspi.Application";
    private const string Component = "org.a11y.atspi.Component";
    private const string ActionIface = "org.a11y.atspi.Action";
    private const string ValueIface = "org.a11y.atspi.Value";
    private const string TextIface = "org.a11y.atspi.Text";
    private const string EditableText = "org.a11y.atspi.EditableText";
    private const string Hypertext = "org.a11y.atspi.Hypertext";
    private const string Hyperlink = "org.a11y.atspi.Hyperlink";
    private const string Properties = "org.freedesktop.DBus.Properties";
    private const string EventObject = "org.a11y.atspi.Event.Object";

    [Flags]
    private enum Ifaces : ushort
    {
        Accessible = 1,
        Application = 2,
        Component = 4,
        Action = 8,
        Value = 16,
        Text = 32,
        EditableText = 64,
        Hypertext = 128,
        Hyperlink = 256,
    }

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
                SemanticNode node = nodes[i];
                Index[node.VisualId] = i;
                if (node.Is(SemanticState.Focused))
                {
                    Focused = i;
                }

                if (node.Parent < 0)
                {
                    IndexInParent[i] = Roots.Count;
                    Roots.Add(i);
                    continue;
                }

                List<int> siblings = Children[node.Parent] ??= [];
                IndexInParent[i] = siblings.Count;
                siblings.Add(i);
            }
        }

        public int ChildCount(int index) => index < 0 ? Roots.Count : Children[index]?.Count ?? 0;

        public int Child(int index, int position)
        {
            List<int>? children = index < 0 ? Roots : Children[index];
            return children != null && (uint)position < (uint)children.Count ? children[position] : -2;
        }

        /// <summary>The window an element is in (its root).</summary>
        public int RootOf(int index)
        {
            while (Nodes[index].Parent >= 0)
            {
                index = Nodes[index].Parent;
            }

            return index;
        }
    }

    private View? _view, _published;
    private long _publishedVersion = long.MinValue;

    private View BuildView()
    {
        var view = new View(_tree.GetSemantics());
        if (view.Nodes.Count > 0)
        {
            ActiveFrameNow = view.Nodes[0].VisualId;
        }

        return view;
    }

    /// <summary>Visual id of the active window, or -1.</summary>
    private int ActiveFrameNow { get => _frames?.ActiveFrame ?? (WindowActive ? field : -1); set; } = -1;

    private View CurrentView() => _view ??= BuildView();

    private sealed class DBusErrorException(string name, string message) : Exception(message)
    {
        public string Name { get; } = name;
    }

    private static string PathOf(View view, int index)
        => index < 0 ? RootPath : NodePrefix + view.Nodes[index].VisualId.ToString(CultureInfo.InvariantCulture);

    private void WriteRef(View view, int index)
    {
        if (index == -2)
        {
            _writer.Reference("", NullPath);
        }
        else
        {
            _writer.Reference(BusName, PathOf(view, index));
        }
    }

    // Requests ---------------------------------------------------------------------------------------

    private int OnMessage(nint message)
    {
        int type = DBus.dbus_message_get_type(message);
        string interfaceName = DBus.Str(DBus.dbus_message_get_interface(message)) ?? "";
        string member = DBus.Str(DBus.dbus_message_get_member(message)) ?? "";
        if (type == DBus.MessageSignal)
        {
            if (interfaceName == "org.a11y.atspi.Registry")
            {
                OnRegistrySignal(message, member);
            }

            return DBus.HandlerNotYetHandled;
        }

        if (type != DBus.MessageMethodCall)
        {
            return DBus.HandlerNotYetHandled;
        }

        string path = DBus.Str(DBus.dbus_message_get_path(message)) ?? "";
        RequestsHandled++;
        if (_trace)
        {
            string? signature = DBus.Str(DBus.dbus_message_get_signature(message));
            Console.Error.WriteLine($"[gpu-cs] accessibility: {path} {interfaceName}.{member}({signature})");
        }

        nint reply = 0;
        string? errorName = null;
        string? errorText = null;
        try
        {
            reply = Handle(message, path, interfaceName, member);
            if (reply == 0)
            {
                errorName = "org.freedesktop.DBus.Error.UnknownMethod";
                errorText = $"no {interfaceName}.{member} on {path}";
            }
        }
        catch (DBusErrorException error)
        {
            (errorName, errorText) = (error.Name, error.Message);
        }
        catch (ArgumentException error)
        {
            (errorName, errorText) = ("org.freedesktop.DBus.Error.InvalidArgs", error.Message);
        }
        catch (Exception error)
        {
            (errorName, errorText) = ("org.freedesktop.DBus.Error.Failed", error.Message);
        }

        if (errorName != null)
        {
            if (reply != 0)
            {
                DBus.dbus_message_unref(reply);
            }

            if (_trace)
            {
                Console.Error.WriteLine($"[gpu-cs] accessibility:   error {errorName}: {errorText}");
            }

            byte* errorNameText = DBus.Utf8(errorName), errorMessageText = DBus.Utf8(errorText ?? "");
            reply = DBus.dbus_message_new_error(message, errorNameText, errorMessageText);
            DBus.Free(errorNameText);
            DBus.Free(errorMessageText);
        }

        if (DBus.dbus_message_get_no_reply(message) == 0)
        {
            DBus.dbus_connection_send(_connection, reply, null);
        }

        DBus.dbus_message_unref(reply);
        return DBus.HandlerHandled;
    }

    private void OnRegistrySignal(nint message, string member)
    {
        _reader.Begin(message);
        if (member == "EventListenerRegistered")
        {
            string bus = _reader.String(), ev = _reader.String();
            _listeners.Add((bus, ev));
        }
        else if (member == "EventListenerDeregistered")
        {
            string bus = _reader.String(), ev = _reader.String();
            // When a client leaves, the registry sends one signal with an empty event: all of that bus's listeners.
            for (int i = _listeners.Count - 1; i >= 0; i--)
            {
                if (_listeners[i].Bus == bus && (ev.Length == 0 || _listeners[i].Event == ev))
                {
                    _listeners.RemoveAt(i);
                    if (ev.Length != 0)
                    {
                        break;
                    }
                }
            }
        }

        bool was = Listening;
        Listening = _listeners.Count > 0;
        if (Listening && !was)
        {
            // Start from what is there now; changes from here on are announced.
            _published = BuildView();
            _publishedVersion = _tree.SemanticVersion;
            _activeFrameSent = int.MinValue; // announce the windows' state to the newcomer
        }

        if (!Listening)
        {
            _published = null;
        }

        if (_trace)
        {
            Console.Error.WriteLine($"[gpu-cs] accessibility: {member}, {_listeners.Count} listeners");
        }
    }

    private nint NewReply(nint message)
    {
        nint reply = DBus.dbus_message_new_method_return(message);
        _writer.Begin(reply);
        return reply;
    }

    private nint Handle(nint message, string path, string interfaceName, string member)
    {
        _reader.Begin(message);
        if (interfaceName == "org.freedesktop.DBus.Introspectable" && member == "Introspect")
        {
            nint reply = NewReply(message);
            _writer.String(Introspection);
            return reply;
        }

        if (path == "/org/a11y/atspi/cache")
        {
            if (member != "GetItems")
            {
                return 0;
            }

            nint reply = NewReply(message);
            _writer.EmptyArray("((so)(so)(so)iiassusau)");
            return reply;
        }

        View view = CurrentView();
        bool hyperlink = path.StartsWith(HyperlinkPrefix, StringComparison.Ordinal);
        int index = hyperlink ? ResolveHyperlink(view, path) : Resolve(view, path);
        Ifaces has = hyperlink ? Ifaces.Hyperlink : InterfacesOf(view, index);
        if (interfaceName == Properties)
        {
            string target = member is "Get" or "GetAll" or "Set" ? _reader.String() : "";
            if (!Has(has, target))
            {
                throw new DBusErrorException("org.freedesktop.DBus.Error.UnknownInterface", $"{path} has no {target}");
            }

            return member switch
            {
                "Get" => PropertyGet(message, view, index, target, _reader.String()),
                "GetAll" => PropertyGetAll(message, view, index, target),
                "Set" => PropertySet(message, view, index, target, _reader.String()),
                _ => 0,
            };
        }

        if (!Has(has, interfaceName))
        {
            return 0;
        }

        return interfaceName switch
        {
            Accessible => HandleAccessible(message, view, index, member),
            Application => member switch
            {
                "GetLocale" => StringReply(message, Locale),
                "GetApplicationBusAddress" => StringReply(message, ""), // no peer-to-peer connections
                _ => 0,
            },
            Component => HandleComponent(message, view, index, member),
            ActionIface => HandleAction(message, view, index, member),
            TextIface => HandleText(message, view, index, member),
            EditableText => HandleEditable(message, view, index, member),
            Hypertext => HandleHypertext(message, view, index, member),
            Hyperlink => HandleHyperlink(message, view, index, member),
            _ => 0,
        };
    }

    private const string Introspection =
        "<!DOCTYPE node PUBLIC \"-//freedesktop//DTD D-BUS Object Introspection 1.0//EN\" "
        + "\"http://www.freedesktop.org/standards/dbus/1.0/introspect.dtd\">\n"
        + "<node><interface name=\"org.a11y.atspi.Accessible\"/><interface name=\"org.a11y.atspi.Component\"/>"
        + "<interface name=\"org.freedesktop.DBus.Properties\"/></node>";

    private static int Resolve(View view, string path)
    {
        if (path == RootPath)
        {
            return -1;
        }

        if (path.StartsWith(NodePrefix, StringComparison.Ordinal)
            && int.TryParse(path.AsSpan(NodePrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int id)
            && view.Index.TryGetValue(id, out int index))
        {
            return index;
        }

        throw new DBusErrorException("org.freedesktop.DBus.Error.UnknownObject", $"{path} is gone");
    }

    private static int ResolveHyperlink(View view, string path)
    {
        ReadOnlySpan<char> digits = path.AsSpan(HyperlinkPrefix.Length);
        if (int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int id)
            && view.Index.TryGetValue(id, out int index)
            && view.Nodes[index].Role == Role.Link)
        {
            return index;
        }

        throw new DBusErrorException("org.freedesktop.DBus.Error.UnknownObject", $"{path} is gone");
    }

    private static bool Has(Ifaces has, string interfaceName) => interfaceName switch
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

    private static Ifaces InterfacesOf(View view, int index)
    {
        if (index < 0)
        {
            return Ifaces.Accessible | Ifaces.Application;
        }

        Ifaces has = Ifaces.Accessible | Ifaces.Component;
        SemanticNode node = view.Nodes[index];
        switch (node.Role)
        {
            case Role.Slider or Role.ProgressBar or Role.Separator:
                has |= Ifaces.Value;
                break;
            case Role.TextField or Role.PasswordText:
                has |= Ifaces.Text | Ifaces.EditableText;
                if (LinkCount(view, index) > 0)
                {
                    has |= Ifaces.Hypertext; // a rich editor's links
                }

                break;
            case Role.SpinButton:
                has |= Ifaces.Value | Ifaces.Text | Ifaces.EditableText;
                break;
            case Role.Text:
                has |= Ifaces.Text;
                if (LinkCount(view, index) > 0)
                {
                    has |= Ifaces.Hypertext;
                }

                break;
            case Role.ComboBox:
                has |= Ifaces.Text;
                break; // its value, read as the displayed text
        }

        if (ActionCount(view, index) > 0)
        {
            has |= Ifaces.Action;
        }

        return has;
    }

    private static readonly string Locale = ReadLocale();

    // LC_ALL, else LANG, else "C", without its encoding (en_GB.UTF-8 is en_GB).
    private static string ReadLocale()
    {
        string locale = "C";
        if (Environment.GetEnvironmentVariable("LC_ALL") is { Length: > 0 } all)
        {
            locale = all;
        }
        else if (Environment.GetEnvironmentVariable("LANG") is { Length: > 0 } lang)
        {
            locale = lang;
        }

        return locale.Split('.')[0];
    }

    private nint StringReply(nint message, string text)
    {
        nint reply = NewReply(message);
        _writer.String(text);
        return reply;
    }

    private nint BoolReply(nint message, bool value)
    {
        nint reply = NewReply(message);
        _writer.Bool(value);
        return reply;
    }

    private nint IntReply(nint message, int value)
    {
        nint reply = NewReply(message);
        _writer.Int32(value);
        return reply;
    }

    // Roles and states ----------------------------------------------------------------------------

    private static string? LandmarkName(Role role) => role switch
    {
        Role.Main => "main",
        Role.Navigation => "navigation",
        Role.Region => "region",
        Role.Complementary => "complementary",
        _ => null,
    };

    private static (uint Role, string Name) RoleOf(View view, int index)
    {
        if (index < 0)
        {
            return (75, "application");
        }

        SemanticNode node = view.Nodes[index];
        bool inList = node.Parent >= 0 && view.Nodes[node.Parent].Role == Role.List;
        if (inList && node.Role is Role.Text or Role.Button or Role.Group)
        {
            return (32, "list item");
        }

        return node.Role switch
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
            Role.Document => (82, "document frame"),
            Role.BlockQuote => (105, "block quote"),
            Role.Main or Role.Navigation or Role.Region or Role.Complementary => (110, "landmark"),
            Role.Article => (109, "article"),
            Role.Log => (111, "log"),
            _ => (67, "unknown"),
        };
    }

    // AT-SPI state numbers.
    private const int Active = 1;
    private const int Busy = 3;
    private const int Checkable = 41;
    private const int Checked = 4;
    private const int Collapsed = 5;
    private const int Editable = 7;
    private const int Enabled = 8;
    private const int Expandable = 9;
    private const int Expanded = 10;
    private const int Focusable = 11;
    private const int Focused = 12;
    private const int Horizontal = 14;
    private const int Pressed = 20;
    private const int Selectable = 22;
    private const int Selected = 23;
    private const int Sensitive = 24;
    private const int Showing = 25;
    private const int SingleLine = 26;
    private const int Visible = 30;
    private const int Indeterminate = 32;
    private const int MultiLine = 17;
    private const int IsDefault = 39;
    private const int SelectableText = 38;
    private const int HasPopup = 42;
    private const int ReadOnly = 43;
    private const int InvalidEntry = 36;
    private const int Modal = 16;

    private ulong StatesOf(View view, int index)
    {
        if (index < 0)
        {
            return 0;
        }

        SemanticNode node = view.Nodes[index];
        return CommonStates(node) | RoleStates(node) | OwnStates(node);
    }

    // The states any element may have.
    private static ulong CommonStates(SemanticNode node) =>
        (node.Is(SemanticState.Disabled) ? 0 : Bit(Enabled) | Bit(Sensitive))
        | When(node.Is(SemanticState.ReadOnly), Bit(ReadOnly))
        | When(node.Is(SemanticState.Busy), Bit(Busy))
        | When(node.Is(SemanticState.Invalid) && node.Role != Role.Image, Bit(InvalidEntry))
        | When(node.Is(SemanticState.Visible), Bit(Visible) | Bit(Showing))
        | When(node.Is(SemanticState.Focusable), Bit(Focusable))
        | When(node.Is(SemanticState.Focused), Bit(Focused))
        | When(node.Is(SemanticState.Pressed), Bit(Pressed))
        | When(node.Is(SemanticState.SelectableText), Bit(SelectableText))
        | When(node.Is(SemanticState.Default), Bit(IsDefault));

    // The states an element's role gives it: a checkbox can be checked, a field edited.
    private ulong RoleStates(SemanticNode node)
    {
        ulong states = 0;
        switch (node.Role)
        {
            case Role.Window:
                states |= Bit(Visible) | Bit(Showing);
                if (node.VisualId == ActiveFrameNow)
                {
                    states |= Bit(Active);
                }

                break;
            case Role.Checkbox or Role.Switch or Role.RadioButton or Role.CheckMenuItem:
                states |= Bit(Checkable);
                if (node.Is(SemanticState.Checked))
                {
                    states |= Bit(Checked);
                }

                break;
            case Role.Tab or Role.Option or Role.TableRow or Role.TableCell
                when node.Role is not (Role.TableRow or Role.TableCell) || node.Is(SemanticState.Focusable):
                states |= Bit(Selectable);
                if (node.Is(SemanticState.Selected))
                {
                    states |= Bit(Selected);
                }

                break;
            case Role.TreeItem:
                states |= Bit(Selectable);
                if (node.Is(SemanticState.Selected))
                {
                    states |= Bit(Selected);
                }

                if (node.Is(SemanticState.Expandable))
                {
                    states |= Bit(Expandable) | Bit(node.Is(SemanticState.Expanded) ? Expanded : Collapsed);
                }

                break;
            case Role.Button when node.Is(SemanticState.Expandable): // an expander's header
                states |= Bit(Expandable) | Bit(node.Is(SemanticState.Expanded) ? Expanded : Collapsed);
                break;
            case Role.ComboBox:
            case Role.MenuItem when node.Is(SemanticState.Expandable):
                states |= Bit(Expandable) | Bit(HasPopup) | Bit(node.Is(SemanticState.Expanded) ? Expanded : Collapsed);
                break;
            case Role.ProgressBar:
                states |= Bit(ReadOnly) | Bit(Horizontal);
                if (node.Value == null)
                {
                    states |= Bit(Indeterminate);
                }

                break;
            case Role.TextField or Role.SpinButton or Role.PasswordText:
                states |= Bit(node.MultiLine ? MultiLine : SingleLine) | Bit(SelectableText);
                if (!node.Is(SemanticState.ReadOnly))
                {
                    states |= Bit(Editable);
                }

                break;
            case Role.Slider:
                states |= Bit(Horizontal);
                break;
        }

        return states;
    }

    // What an app's own control says itself (Checked(null), Expanded, Selected), whatever its role.
    private static ulong OwnStates(SemanticNode node) =>
        When(node.Is(SemanticState.Mixed), Bit(Checkable) | Bit(Indeterminate))
        | When(node.Is(SemanticState.Expandable),
            Bit(Expandable) | Bit(node.Is(SemanticState.Expanded) ? Expanded : Collapsed))
        | When(node.Is(SemanticState.Selected), Bit(Selectable) | Bit(Selected))
        | When(node.Is(SemanticState.Modal), Bit(Modal));

    private static ulong When(bool condition, ulong bits) => condition ? bits : 0;

    private static ulong Bit(int state) => 1UL << state;

    // Editable single-line text: a text field, a number field's text, a password.
    private static bool IsEntry(Role role) => role is Role.TextField or Role.SpinButton or Role.PasswordText;

    // A node's actions: the one a click does, then expand and collapse for an expandable one, or increment and
    // decrement for a slider.
    private static int ActionCount(View view, int index)
    {
        if (index < 0)
        {
            return 0;
        }

        SemanticNode node = view.Nodes[index];
        int count = PrimaryAction(node) != null ? 1 : 0;
        if (node.Is(SemanticState.Expandable) && node.Role is not (Role.ComboBox or Role.TreeItem))
        {
            count += 2;
        }

        if (node.Role == Role.Slider)
        {
            count += 2;
        }

        return count;
    }

    private static string? ActionAt(View view, int index, int action)
    {
        if (index < 0 || action < 0)
        {
            return null;
        }

        SemanticNode node = view.Nodes[index];
        string? primary = PrimaryAction(node);
        if (primary != null)
        {
            if (action == 0)
            {
                return primary;
            }

            action--;
        }

        if (node.Is(SemanticState.Expandable) && node.Role is not (Role.ComboBox or Role.TreeItem))
        {
            if (action < 2)
            {
                return action == 0 ? "expand" : "collapse";
            }

            action -= 2;
        }

        if (node.Role == Role.Slider && action < 2)
        {
            return action == 0 ? "increment" : "decrement";
        }

        return null;
    }

    private static string? PrimaryAction(SemanticNode node) => node.Role switch
    {
        Role.Checkbox or Role.Switch => "toggle",
        Role.Button or Role.MenuItem or Role.RadioButton or Role.Tab or Role.Option or Role.TreeItem => "click",
        // not a header row, nor a fixed title; a calendar day
        Role.TableRow or Role.ColumnHeader or Role.TableCell when node.Is(SemanticState.Focusable) => "click",
        Role.CheckMenuItem => "toggle",
        Role.ComboBox => "press",
        Role.Link => "jump",
        _ => null,
    };

    // The window is named after the app (its title) unless it has a label.
    private string NameOf(SemanticNode? node)
        => node == null || (node.Role == Role.Window && node.Name.Length == 0) ? _appName : node.Name;

    private static string TextOf(SemanticNode node)
        => node.Role is Role.TextField or Role.SpinButton or Role.PasswordText or Role.ComboBox
            ? node.Value ?? ""
            : node.Name;

    // Accessible -------------------------------------------------------------------------------------

    private nint HandleAccessible(nint message, View view, int index, string member)
    {
        switch (member)
        {
            case "GetChildren":
                {
                    nint reply = NewReply(message);
                    _writer.Open(DBus.TypeArray, "(so)");
                    for (int position = 0, count = view.ChildCount(index); position < count; position++)
                    {
                        WriteRef(view, view.Child(index, position));
                    }

                    _writer.Close();
                    return reply;
                }
            case "GetChildAtIndex":
                {
                    int position = _reader.Int32();
                    nint reply = NewReply(message);
                    WriteRef(view, view.Child(index, position));
                    return reply;
                }
            case "GetIndexInParent":
                return IntReply(message, index < 0 ? -1 : view.IndexInParent[index]);
            case "GetRole":
                {
                    nint reply = NewReply(message);
                    _writer.UInt32(RoleOf(view, index).Role);
                    return reply;
                }
            case "GetRoleName" or "GetLocalizedRoleName":
                return StringReply(message, RoleOf(view, index).Name);
            case "GetState":
                {
                    ulong states = StatesOf(view, index);
                    nint reply = NewReply(message);
                    _writer.Open(DBus.TypeArray, "u");
                    _writer.UInt32((uint)states);
                    _writer.UInt32((uint)(states >> 32));
                    _writer.Close();
                    return reply;
                }
            case "GetAttributes":
                {
                    nint reply = NewReply(message);
                    _writer.Open(DBus.TypeArray, "{ss}");
                    _writer.Open(DBus.TypeDictEntry);
                    _writer.String("toolkit");
                    _writer.String("gpu-cs");
                    _writer.Close();
                    if (index >= 0 && view.Nodes[index].Key is int key)
                    {
                        _writer.Open(DBus.TypeDictEntry);
                        _writer.String("id");
                        _writer.String(key.ToString(CultureInfo.InvariantCulture));
                        _writer.Close();
                    }

                    // A landmark's kind, which Orca reads from xml-roles as a browser gives it.
                    if (index >= 0 && LandmarkName(view.Nodes[index].Role) is { } landmark)
                    {
                        _writer.Open(DBus.TypeDictEntry);
                        _writer.String("xml-roles");
                        _writer.String(landmark);
                        _writer.Close();
                    }

                    if (index >= 0 && view.Nodes[index].Level > 0)
                    {
                        _writer.Open(DBus.TypeDictEntry);
                        _writer.String("level");
                        _writer.String(view.Nodes[index].Level.ToString(CultureInfo.InvariantCulture));
                        _writer.Close();
                    }

                    _writer.Close();
                    return reply;
                }
            case "GetApplication":
                {
                    nint reply = NewReply(message);
                    _writer.Reference(BusName, RootPath);
                    return reply;
                }
            case "GetInterfaces":
                {
                    Ifaces has = InterfacesOf(view, index);
                    nint reply = NewReply(message);
                    _writer.Open(DBus.TypeArray, "s");
                    ReadOnlySpan<string> names =
                    [
                        Accessible, Application, Component, ActionIface, ValueIface, TextIface, EditableText,
                        Hypertext, Hyperlink,
                    ];
                    foreach (string name in names)
                    {
                        if (Has(has, name))
                        {
                            _writer.String(name);
                        }
                    }

                    _writer.Close();
                    return reply;
                }
            case "GetRelationSet":
                {
                    nint reply = NewReply(message);
                    _writer.Open(DBus.TypeArray, "(ua(so))");
                    if (index >= 0)
                    {
                        WriteRelations(view, index);
                    }

                    _writer.Close();
                    return reply;
                }
            default:
                return 0;
        }
    }

    // AT-SPI relation types.
    private const uint LabelFor = 1;
    private const uint LabelledBy = 2;
    private const uint DescriptionFor = 17;
    private const uint DescribedBy = 18;

    /// <summary>
    /// LabelledBy() and DescribedBy() both ways: this node's targets, and the nodes that point at it.
    /// </summary>
    private void WriteRelations(View view, int index)
    {
        SemanticNode node = view.Nodes[index];
        Relation(view, LabelledBy, node.LabelledBy);
        Relation(view, DescribedBy, node.DescribedBy);
        Reverse(view, LabelFor, node.VisualId, static x => x.LabelledBy);
        Reverse(view, DescriptionFor, node.VisualId, static x => x.DescribedBy);
    }

    private void Relation(View view, uint type, int visualId)
    {
        if (visualId == 0 || !view.Index.TryGetValue(visualId, out int target))
        {
            return; // not in the tree (a decoration)
        }

        _writer.Open(DBus.TypeStruct, null);
        _writer.UInt32(type);
        _writer.Open(DBus.TypeArray, "(so)");
        WriteRef(view, target);
        _writer.Close();
        _writer.Close();
    }

    private void Reverse(View view, uint type, int visualId, Func<SemanticNode, int> points)
    {
        bool open = false;
        for (int other = 0; other < view.Nodes.Count; other++)
        {
            if (points(view.Nodes[other]) != visualId)
            {
                continue;
            }

            if (!open)
            {
                _writer.Open(DBus.TypeStruct, null);
                _writer.UInt32(type);
                _writer.Open(DBus.TypeArray, "(so)");
                open = true;
            }

            WriteRef(view, other);
        }

        if (open)
        {
            _writer.Close();
            _writer.Close();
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

    private nint PropertyGet(nint message, View view, int index, string interfaceName, string name)
    {
        nint reply = NewReply(message);
        if (!WriteProperty(view, index, interfaceName, name))
        {
            DBus.dbus_message_unref(reply);
            throw new DBusErrorException(
                "org.freedesktop.DBus.Error.UnknownProperty", $"no property {interfaceName}.{name}");
        }

        return reply;
    }

    private nint PropertyGetAll(nint message, View view, int index, string interfaceName)
    {
        nint reply = NewReply(message);
        _writer.Open(DBus.TypeArray, "{sv}");
        if (PropertyNames.TryGetValue(interfaceName, out string[]? names))
        {
            foreach (string name in names)
            {
                _writer.Open(DBus.TypeDictEntry);
                _writer.String(name);
                WriteProperty(view, index, interfaceName, name);
                _writer.Close();
            }
        }

        _writer.Close();
        return reply;
    }

    private bool WriteProperty(View view, int index, string interfaceName, string name)
    {
        SemanticNode? node = index >= 0 ? view.Nodes[index] : null;
        switch (interfaceName, name)
        {
            case (Accessible, "Name"):
                _writer.VariantString(NameOf(node));
                return true;
            case (Accessible, "Description"):
                _writer.VariantString(node?.Description ?? "");
                return true;
            case (Accessible, "HelpText"):
                _writer.VariantString("");
                return true;
            case (Accessible, "Locale"):
                _writer.VariantString(Locale);
                return true;
            case (Accessible, "AccessibleId"):
                _writer.VariantString(node?.Key is int key ? key.ToString(CultureInfo.InvariantCulture) : "");
                return true;
            case (Accessible, "ChildCount"):
                _writer.VariantInt32(view.ChildCount(index));
                return true;
            case (Accessible, "Parent"):
                if (node == null)
                {
                    _writer.VariantReference(_desktopBus, _desktopPath);
                }
                else
                {
                    _writer.VariantReference(BusName, node.Parent < 0 ? RootPath : PathOf(view, node.Parent));
                }

                return true;
            case (Application, "ToolkitName"):
                _writer.VariantString("gpu-cs");
                return true;
            case (Application, "Version" or "ToolkitVersion"):
                _writer.VariantString(typeof(AtSpiBridge).Assembly.GetName().Version?.ToString() ?? "0");
                return true;
            case (Application, "AtspiVersion"):
                _writer.VariantString("2.1");
                return true;
            case (Application, "InterfaceVersion"):
                _writer.VariantUInt32(0);
                return true;
            case (Application, "Id"):
                _writer.VariantInt32(_applicationId);
                return true;
            case (ValueIface, "MinimumValue"):
                _writer.VariantDouble(node!.Min);
                return true;
            case (ValueIface, "MaximumValue"):
                _writer.VariantDouble(node!.Max);
                return true;
            case (ValueIface, "MinimumIncrement"):
                _writer.VariantDouble(node!.Step);
                return true;
            case (ValueIface, "CurrentValue"):
                _writer.VariantDouble(CurrentValue(node!));
                return true;
            case (ValueIface, "Text"):
                _writer.VariantString(node!.Value ?? "");
                return true;
            case (TextIface, "CharacterCount"):
                _writer.VariantInt32(CodePoints(TextOf(node!), int.MaxValue));
                return true;
            case (TextIface, "CaretOffset"):
                _writer.VariantInt32(node!.Caret < 0 ? 0 : CodePoints(TextOf(node), node.Caret));
                return true;
            case (ActionIface, "NActions"):
                _writer.VariantInt32(ActionCount(view, index));
                return true;
            case (Hyperlink, "NAnchors"):
                _writer.Open(DBus.TypeVariant, "n");
                _writer.Int16(1);
                _writer.Close();
                return true;
            case (Hyperlink, "StartIndex"):
                _writer.VariantInt32(LinkRange(view, index).Start);
                return true;
            case (Hyperlink, "EndIndex"):
                _writer.VariantInt32(LinkRange(view, index).End);
                return true;
            default:
                return false;
        }
    }

    private nint PropertySet(nint message, View view, int index, string interfaceName, string name)
    {
        _reader.Enter(); // the variant
        switch (interfaceName, name)
        {
            case (Application, "Id"):
                _applicationId = _reader.Int32();
                break;
            case (ValueIface, "CurrentValue"):
                // Refused (a disabled slider) is still a plain reply: libatspi aborts on an error reply to a
                // property Set (it unrefs a null reply), which would take the screen reader down with it.
                _actions?.SetValue(view.Nodes[index].VisualId, _reader.Double());
                _view = null;
                break;
            default:
                throw new DBusErrorException(
                    "org.freedesktop.DBus.Error.PropertyReadOnly", $"{interfaceName}.{name} can't be set");
        }

        return NewReply(message);
    }

    // Component --------------------------------------------------------------------------------------

    // A value's number when it has one, else its text read as a number, else 0.
    private static double CurrentValue(SemanticNode node)
    {
        if (!double.IsNaN(node.Number))
        {
            return node.Number;
        }

        bool parsed = double.TryParse(node.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number);
        return parsed ? number : 0;
    }

    private (int X, int Y, int Width, int Height) Extents(View view, int index, uint coords)
    {
        RectF bounds = view.Nodes[index].Bounds;
        float x = bounds.X;
        float y = bounds.Y;
        if (coords == 0)
        {
            (int originX, int originY) = _frames?.FrameOrigin(view.Nodes[view.RootOf(index)].VisualId) ?? WindowOrigin;
            x += originX;
            y += originY;
        }
        else if (coords == 2 && view.Nodes[index].Parent >= 0)
        {
            x -= view.Nodes[view.Nodes[index].Parent].Bounds.X;
            y -= view.Nodes[view.Nodes[index].Parent].Bounds.Y;
        }

        int width = (int)MathF.Round(bounds.Width);
        int height = (int)MathF.Round(bounds.Height);
        return ((int)MathF.Round(x), (int)MathF.Round(y), width, height);
    }

    private nint HandleComponent(nint message, View view, int index, string member)
    {
        switch (member)
        {
            case "GetExtents":
                {
                    (int left, int top, int width, int height) = Extents(view, index, _reader.UInt32());
                    nint reply = NewReply(message);
                    _writer.Open(DBus.TypeStruct);
                    _writer.Int32(left);
                    _writer.Int32(top);
                    _writer.Int32(width);
                    _writer.Int32(height);
                    _writer.Close();
                    return reply;
                }
            case "GetPosition":
                {
                    (int left, int top, int width, int height) = Extents(view, index, _reader.UInt32());
                    nint reply = NewReply(message);
                    _writer.Int32(left);
                    _writer.Int32(top);
                    return reply;
                }
            case "GetSize":
                {
                    (int left, int top, int width, int height) = Extents(view, index, 1);
                    nint reply = NewReply(message);
                    _writer.Int32(width);
                    _writer.Int32(height);
                    return reply;
                }
            case "Contains":
                {
                    int x = _reader.Int32(), y = _reader.Int32();
                    (int left, int top, int width, int height) = Extents(view, index, _reader.UInt32());
                    return BoolReply(message, x >= left && y >= top && x < left + width && y < top + height);
                }
            case "GetAccessibleAtPoint":
                {
                    int x = _reader.Int32(), y = _reader.Int32();
                    int hit = AccessibleAtPoint(view, index, x, y, _reader.UInt32());
                    nint reply = NewReply(message);
                    WriteRef(view, hit);
                    return reply;
                }
            case "GetLayer":
                {
                    nint reply = NewReply(message);
                    _writer.UInt32(view.Nodes[index].Role switch
                    {
                        Role.Window => 7u,
                        Role.Popup or Role.Menu or Role.Tooltip or Role.Dialog or Role.Alert => 5u,
                        _ => 3u
                    });
                    return reply;
                }
            case "GetMDIZOrder":
                {
                    nint reply = NewReply(message);
                    _writer.Int16(0);
                    return reply;
                }
            case "GetAlpha":
                {
                    nint reply = NewReply(message);
                    _writer.Double(view.Nodes[index].Opacity);
                    return reply;
                }
            case "GrabFocus":
                {
                    bool ok = _actions?.Focus(view.Nodes[index].VisualId) ?? false;
                    _view = null;
                    return BoolReply(message, ok);
                }
            case "ScrollTo":
                {
                    bool ok = _actions?.ScrollIntoView(view.Nodes[index].VisualId) ?? false;
                    _view = null;
                    return BoolReply(message, ok);
                }
            case "SetExtents" or "SetPosition" or "SetSize" or "ScrollToPoint":
                return BoolReply(message, false);
            default:
                return 0;
        }
    }

    // The deepest visible element inside index that the point is in, the topmost of those last; -2 for none.
    private int AccessibleAtPoint(View view, int index, int x, int y, uint coords)
    {
        int hit = -2;
        for (int other = index + 1; other < view.Nodes.Count; other++)
        {
            if (!IsInside(view, other, index))
            {
                break; // pre-order: the subtree ends at the first non-descendant
            }

            if (!view.Nodes[other].Is(SemanticState.Visible))
            {
                continue;
            }

            (int left, int top, int width, int height) = Extents(view, other, coords);
            if (x >= left && y >= top && x < left + width && y < top + height)
            {
                hit = other; // deepest, topmost last
            }
        }

        return hit;
    }

    private static bool IsInside(View view, int index, int ancestor)
    {
        if (ancestor < 0)
        {
            return true;
        }

        for (int parent = view.Nodes[index].Parent; parent >= 0; parent = view.Nodes[parent].Parent)
        {
            if (parent == ancestor)
            {
                return true;
            }
        }

        return false;
    }

    // Action -----------------------------------------------------------------------------------------

    private nint HandleAction(nint message, View view, int index, string member)
    {
        // ATK's "mnemonic;sequence;accelerator" form, which Orca splits on ';' to speak the accelerator.
        KeyChord chord = view.Nodes[index].Shortcut;
        string binding = chord.IsNone ? "" : ";;" + chord.ToAccelerator();
        bool primary = PrimaryAction(view.Nodes[index]) != null;
        switch (member)
        {
            case "GetActions":
                {
                    nint reply = NewReply(message);
                    _writer.Open(DBus.TypeArray, "(sss)");
                    for (int action = 0, count = ActionCount(view, index); action < count; action++)
                    {
                        _writer.Open(DBus.TypeStruct);
                        _writer.String(ActionAt(view, index, action)!);
                        _writer.String("");
                        _writer.String(action == 0 && primary ? binding : "");
                        _writer.Close();
                    }

                    _writer.Close();
                    return reply;
                }
            case "GetName" or "GetLocalizedName":
                return StringReply(message, ActionAt(view, index, _reader.Int32()) ?? "");
            case "GetKeyBinding":
                return StringReply(message, _reader.Int32() == 0 && primary ? binding : "");
            case "GetDescription":
                _reader.Int32();
                return StringReply(message, "");
            case "DoAction":
                {
                    int id = view.Nodes[index].VisualId;
                    bool ok = ActionAt(view, index, _reader.Int32()) switch
                    {
                        null => false,
                        "expand" => _actions?.Expand(id, true) ?? false,
                        "collapse" => _actions?.Expand(id, false) ?? false,
                        "increment" => _actions?.Step(id, 1) ?? false,
                        "decrement" => _actions?.Step(id, -1) ?? false,
                        _ => _actions?.Activate(id) ?? false,
                    };
                    _view = null;
                    return BoolReply(message, ok);
                }
            default:
                return 0;
        }
    }

    // Hypertext and hyperlinks -------------------------------------------------------------------------
    // A paragraph's links are its children; each is its own hyperlink (anchor 0 is the link object itself).

    private static int LinkCount(View view, int index)
    {
        int count = 0;
        for (int position = 0, childCount = view.ChildCount(index); position < childCount; position++)
        {
            if (view.Nodes[view.Child(index, position)].Role == Role.Link)
            {
                count++;
            }
        }

        return count;
    }

    private static int LinkAt(View view, int index, int link)
    {
        for (int position = 0, childCount = view.ChildCount(index), seen = 0; position < childCount; position++)
        {
            int child = view.Child(index, position);
            if (view.Nodes[child].Role != Role.Link)
            {
                continue;
            }

            if (seen++ == link)
            {
                return child;
            }
        }

        return -2;
    }

    /// <summary>A link's characters in its paragraph's text, in code points.</summary>
    private static (int Start, int End) LinkRange(View view, int index)
    {
        SemanticNode node = view.Nodes[index];
        if (node.Parent < 0 || node.LinkStart < 0)
        {
            return (0, 0);
        }

        string text = TextOf(view.Nodes[node.Parent]);
        return (CodePoints(text, node.LinkStart), CodePoints(text, node.LinkEnd));
    }

    private nint HandleHypertext(nint message, View view, int index, string member)
    {
        switch (member)
        {
            case "GetNLinks":
                return IntReply(message, LinkCount(view, index));
            case "GetLink":
                {
                    int link = LinkAt(view, index, _reader.Int32());
                    nint reply = NewReply(message);
                    if (link < 0)
                    {
                        WriteRef(view, -2);
                    }
                    else
                    {
                        string id = view.Nodes[link].VisualId.ToString(CultureInfo.InvariantCulture);
                        _writer.Reference(BusName, HyperlinkPrefix + id);
                    }

                    return reply;
                }
            case "GetLinkIndex":
                {
                    int at = _reader.Int32();
                    for (int link = 0, count = LinkCount(view, index); link < count; link++)
                    {
                        (int start, int end) = LinkRange(view, LinkAt(view, index, link));
                        if (at >= start && at < end)
                        {
                            return IntReply(message, link);
                        }
                    }

                    return IntReply(message, -1);
                }
            default:
                return 0;
        }
    }

    private nint HandleHyperlink(nint message, View view, int index, string member)
    {
        switch (member)
        {
            case "GetObject":
                {
                    int anchor = _reader.Int32();
                    nint reply = NewReply(message);
                    WriteRef(view, anchor == 0 ? index : -2);
                    return reply;
                }
            case "GetURI":
                _reader.Int32();
                return StringReply(message, view.Nodes[index].Uri ?? "");
            case "IsValid":
                return BoolReply(message, true);
            default:
                return 0;
        }
    }

    // Text -------------------------------------------------------------------------------------------
    // Offsets are in characters (code points), as AT-SPI counts them; the editor indexes UTF-16.

    internal static int CodePoints(string text, int utf16End)
    {
        int end = Math.Min(utf16End, text.Length), count = 0;
        for (int index = 0; index < end; index++)
        {
            if (!char.IsLowSurrogate(text[index]) || index == 0 || !char.IsHighSurrogate(text[index - 1]))
            {
                count++;
            }
        }

        return count;
    }

    internal static int Utf16(string text, int codePoint)
    {
        if (codePoint <= 0)
        {
            return 0;
        }

        int count = 0;
        for (int index = 0; index < text.Length; index++)
        {
            if (char.IsLowSurrogate(text[index]) && index > 0 && char.IsHighSurrogate(text[index - 1]))
            {
                continue;
            }

            if (count == codePoint)
            {
                return index;
            }

            count++;
        }

        return text.Length;
    }

    private static bool IsWordChar(string text, int index)
        => index < text.Length
            && (char.IsLetterOrDigit(text[index]) || char.IsSurrogate(text[index]) || text[index] is '_' or '\'');

    // Word at a UTF-16 index: [start, end) of the word containing it, or the next one after it.
    private static (int Start, int End) WordAround(string text, int at)
    {
        int start = Math.Clamp(at, 0, text.Length);
        if (!IsWordChar(text, start) && start > 0 && IsWordChar(text, start - 1))
        {
            start--;
        }

        while (start < text.Length && !IsWordChar(text, start))
        {
            start++;
        }

        while (start > 0 && IsWordChar(text, start - 1))
        {
            start--;
        }

        int end = start;
        while (end < text.Length && IsWordChar(text, end))
        {
            end++;
        }

        return (start, end);
    }

    // AT-SPI text boundaries: CHAR 0, WORD_START 1, WORD_END 2, SENTENCE_START 3, SENTENCE_END 4, LINE_START 5,
    // LINE_END 6.
    // which: -1 before, 0 at, +1 after. Single-line text: sentences and lines are the whole text.
    private static (int Start, int End) Boundary(string text, int at, uint type, int which)
    {
        int len = text.Length;
        at = Math.Clamp(at, 0, len);
        switch (type)
        {
            case 0:
                {
                    int target = which switch
                    {
                        -1 => Prev(text, at),
                        1 => Next(text, at),
                        _ => at
                    };
                    if (which == -1 && at == 0)
                    {
                        return (0, 0);
                    }

                    return target >= len ? (len, len) : (target, Next(text, target));
                }
            case 1 or 2:
                {
                    (int wordStart, int wordEnd) = WordAround(text, at);
                    if (which == -1)
                    {
                        if (wordStart == 0)
                        {
                            return (0, 0);
                        }

                        (wordStart, wordEnd) = WordAround(text, PrevWordEnd(text, wordStart));
                    }
                    else if (which == 1)
                    {
                        if (wordEnd >= len)
                        {
                            return (len, len);
                        }

                        (wordStart, wordEnd) = WordAround(text, wordEnd);
                        if (wordStart >= len)
                        {
                            return (len, len);
                        }
                    }

                    // WORD_START runs from a word's start to the next word's start; WORD_END from the last word's end
                    // to this one's.
                    if (type == 1)
                    {
                        int next = WordAround(text, wordEnd).Start;
                        return (wordStart, next > wordEnd ? next : wordEnd);
                    }

                    int prevEnd = wordStart;
                    while (prevEnd > 0 && !IsWordChar(text, prevEnd - 1))
                    {
                        prevEnd--;
                    }

                    return (prevEnd, wordEnd);
                }
            default:
                return which switch
                {
                    0 => (0, len),
                    < 0 => (0, 0),
                    _ => (len, len),
                };
        }
    }

    private static int PrevWordEnd(string text, int at)
    {
        int index = at;
        while (index > 0 && !IsWordChar(text, index - 1))
        {
            index--;
        }

        return Math.Max(0, index - 1);
    }

    // The index one character on, or back: two UTF-16 units over a surrogate pair.
    private static int Next(string text, int index)
    {
        if (index >= text.Length)
        {
            return text.Length;
        }

        bool pair = char.IsHighSurrogate(text[index]) && index + 1 < text.Length;
        return index + (pair ? 2 : 1);
    }

    private static int Prev(string text, int index)
    {
        if (index <= 0)
        {
            return 0;
        }

        bool pair = index >= 2 && char.IsLowSurrogate(text[index - 1]) && char.IsHighSurrogate(text[index - 2]);
        return index - (pair ? 2 : 1);
    }

    private nint TextRangeReply(nint message, string text, int start, int end)
    {
        nint reply = NewReply(message);
        _writer.String(text[start..end]);
        _writer.Int32(CodePoints(text, start));
        _writer.Int32(CodePoints(text, end));
        return reply;
    }

    private nint HandleText(nint message, View view, int index, string member)
    {
        SemanticNode node = view.Nodes[index];
        string text = TextOf(node);
        switch (member)
        {
            case "GetText":
                {
                    int start = Utf16(text, _reader.Int32());
                    int endOffset = _reader.Int32();
                    int end = endOffset < 0 ? text.Length : Utf16(text, endOffset);
                    return StringReply(message, end > start ? text[start..end] : "");
                }
            case "GetCharacterAtOffset":
                {
                    int start = Utf16(text, _reader.Int32());
                    return IntReply(message, start < text.Length ? char.ConvertToUtf32(text, start) : 0);
                }
            case "GetTextAtOffset" or "GetTextBeforeOffset" or "GetTextAfterOffset":
                {
                    int at = Utf16(text, _reader.Int32());
                    uint type = _reader.UInt32();
                    int which = member switch
                    {
                        "GetTextAtOffset" => 0,
                        "GetTextBeforeOffset" => -1,
                        _ => 1,
                    };
                    (int start, int end) = Boundary(text, at, type, which);
                    return TextRangeReply(message, text, start, end);
                }
            case "GetStringAtOffset":
                {
                    // Granularity: CHAR 0, WORD 1, SENTENCE 2, LINE 3, PARAGRAPH 4.
                    int at = Utf16(text, _reader.Int32());
                    uint granularity = _reader.UInt32();
                    (int start, int end) = granularity switch
                    {
                        0 => at >= text.Length ? (text.Length, text.Length) : (at, Next(text, at)),
                        1 => WordAround(text, at),
                        _ => (0, text.Length),
                    };
                    return TextRangeReply(message, text, start, end);
                }
            case "SetCaretOffset" or "GetNSelections" or "GetSelection" or "AddSelection" or "SetSelection"
                or "RemoveSelection":
                return HandleSelection(message, node, text, member);
            case "GetAttributeValue" or "GetAttributes" or "GetAttributeRun" or "GetDefaultAttributes"
                or "GetDefaultAttributeSet":
                return HandleTextAttributes(message, node, text, member);
            case "GetCharacterExtents" or "GetRangeExtents":
                return CharacterExtents(message, view, index, member);
            case "GetOffsetAtPoint":
                return IntReply(message, -1);
            case "GetBoundedRanges":
                {
                    nint reply = NewReply(message);
                    _writer.EmptyArray("(iisv)");
                    return reply;
                }
            case "ScrollSubstringTo" or "ScrollSubstringToPoint":
                return BoolReply(message, false);
            default:
                return 0;
        }
    }

    // The caret and the selection in a text: where they are, and moving them in a field.
    private nint HandleSelection(nint message, SemanticNode node, string text, string member)
    {
        int id = node.VisualId;
        switch (member)
        {
            case "SetCaretOffset":
                {
                    int at = Utf16(text, _reader.Int32());
                    bool ok = IsEntry(node.Role) && (_actions?.Select(id, at, at) ?? false);
                    _view = null;
                    return BoolReply(message, ok);
                }
            case "GetNSelections":
                return IntReply(message, node.Caret >= 0 && node.Caret != node.Anchor ? 1 : 0);
            case "GetSelection":
                {
                    _reader.Int32();
                    int start = Math.Min(node.Caret, node.Anchor), end = Math.Max(node.Caret, node.Anchor);
                    nint reply = NewReply(message);
                    _writer.Int32(start < 0 || start == end ? 0 : CodePoints(text, start));
                    _writer.Int32(start < 0 || start == end ? 0 : CodePoints(text, end));
                    return reply;
                }
            case "AddSelection" or "SetSelection":
                {
                    if (member == "SetSelection")
                    {
                        _reader.Int32();
                    }

                    int start = Utf16(text, _reader.Int32()), end = Utf16(text, _reader.Int32());
                    bool ok = IsEntry(node.Role) && (_actions?.Select(id, start, end) ?? false);
                    _view = null;
                    return BoolReply(message, ok);
                }
            case "RemoveSelection":
                {
                    bool ok = IsEntry(node.Role)
                        && node.Caret >= 0
                        && (_actions?.Select(id, node.Caret, node.Caret) ?? false);
                    _view = null;
                    return BoolReply(message, ok);
                }
            default:
                return 0;
        }
    }

    // A text's formatting: the run of it around an offset, or one attribute there.
    private nint HandleTextAttributes(nint message, SemanticNode node, string text, string member)
    {
        switch (member)
        {
            case "GetAttributeValue":
                {
                    int at = Utf16(text, _reader.Int32());
                    string attribute = _reader.String();
                    (RichMark marks, bool wrong, _, _) = RunAt(node, text, at);
                    foreach ((string key, string value) in AttributesOf(marks, wrong))
                    {
                        if (key == attribute)
                        {
                            return StringReply(message, value);
                        }
                    }

                    return StringReply(message, "");
                }
            case "GetAttributes" or "GetAttributeRun":
                {
                    // The run of equal formatting around the offset (defaults aren't repeated).
                    int at = Utf16(text, _reader.Int32());
                    (RichMark marks, bool wrong, int start, int end) = RunAt(node, text, at);
                    nint reply = NewReply(message);
                    WriteAttributes(marks, wrong);
                    _writer.Int32(CodePoints(text, start));
                    _writer.Int32(CodePoints(text, end));
                    return reply;
                }
            case "GetDefaultAttributes" or "GetDefaultAttributeSet":
                {
                    nint reply = NewReply(message);
                    _writer.EmptyArray("{ss}");
                    return reply;
                }
            default:
                return 0;
        }
    }

    private nint CharacterExtents(nint message, View view, int index, string member)
    {
        // The element's box: per-character boxes aren't exposed yet.
        _reader.Int32();
        if (member == "GetRangeExtents")
        {
            _reader.Int32();
        }

        (int left, int top, int width, int height) = Extents(view, index, _reader.UInt32());
        nint reply = NewReply(message);
        if (member == "GetRangeExtents")
        {
            _writer.Open(DBus.TypeStruct);
        }

        _writer.Int32(left);
        _writer.Int32(top);
        _writer.Int32(width);
        _writer.Int32(height);
        if (member == "GetRangeExtents")
        {
            _writer.Close();
        }

        return reply;
    }

    // The formatted run holding a UTF-16 offset, or the plain stretch between runs (rich-text editors, and fields
    // with misspelled words).
    private static (RichMark Marks, bool Misspelled, int Start, int End) RunAt(SemanticNode node, string text, int at)
    {
        if (node.TextRuns is not { } runs)
        {
            return (RichMark.None, false, 0, text.Length);
        }

        int start = 0;
        foreach (TextAttributeRun run in runs)
        {
            if (at < run.Start)
            {
                return (RichMark.None, false, start, run.Start);
            }

            if (at < run.End)
            {
                return (run.Marks, run.Misspelled, run.Start, run.End);
            }

            start = run.End;
        }

        return (RichMark.None, false, start, text.Length);
    }

    // AT-SPI's text attribute names, as GTK and browsers give them.
    private static List<(string, string)> AttributesOf(RichMark marks, bool misspelled)
    {
        var list = new List<(string, string)>(4);
        if (misspelled)
        {
            list.Add(("invalid", "spelling"));
        }

        if ((marks & RichMark.Bold) != 0)
        {
            list.Add(("weight", "700"));
        }

        if ((marks & RichMark.Italic) != 0)
        {
            list.Add(("style", "italic"));
        }

        if ((marks & (RichMark.Underline | RichMark.Link)) != 0)
        {
            list.Add(("underline", "single"));
        }

        if ((marks & RichMark.Strikethrough) != 0)
        {
            list.Add(("strikethrough", "true"));
        }

        if ((marks & RichMark.Code) != 0)
        {
            list.Add(("family-name", "monospace"));
        }

        return list;
    }

    private void WriteAttributes(RichMark marks, bool misspelled)
    {
        List<(string, string)> attributes = AttributesOf(marks, misspelled);
        if (attributes.Count == 0)
        {
            _writer.EmptyArray("{ss}");
            return;
        }

        _writer.Open(DBus.TypeArray, "{ss}");
        foreach ((string key, string value) in attributes)
        {
            _writer.Open(DBus.TypeDictEntry);
            _writer.String(key);
            _writer.String(value);
            _writer.Close();
        }

        _writer.Close();
    }

    private nint HandleEditable(nint message, View view, int index, string member)
    {
        SemanticNode node = view.Nodes[index];
        string current = node.Value ?? "";
        string? result = null;
        switch (member)
        {
            case "SetTextContents":
                result = _reader.String();
                break;
            case "InsertText":
                {
                    int at = Utf16(current, _reader.Int32());
                    string text = _reader.String();
                    int length = _reader.Int32();
                    if (length >= 0 && length < CodePoints(text, text.Length))
                    {
                        text = text[..Utf16(text, length)];
                    }

                    if (_actions?.ReplaceText(node.VisualId, at, at, text) == true)
                    {
                        _view = null;
                        return BoolReply(message, true);
                    }

                    result = current[..at] + text + current[at..];
                    break;
                }
            case "DeleteText":
                {
                    int start = Utf16(current, _reader.Int32()), end = Utf16(current, _reader.Int32());
                    if (end > start && _actions?.ReplaceText(node.VisualId, start, end, "") == true)
                    {
                        _view = null;
                        return BoolReply(message, true);
                    }

                    if (end > start)
                    {
                        result = current[..start] + current[end..];
                    }
                    else
                    {
                        return BoolReply(message, false);
                    }

                    break;
                }
            case "CopyText":
                return NewReply(message);
            case "CutText" or "PasteText":
                return BoolReply(message, false);
            default:
                return 0;
        }

        bool ok = _actions?.SetText(node.VisualId, result) ?? false;
        _view = null;
        return BoolReply(message, ok);
    }

    // Events -----------------------------------------------------------------------------------------

    private void Emit(
        string path, string interfaceName, string member, string detail, int detail1, int detail2, char variant,
        object? value)
    {
        byte* pathText = DBus.Utf8(path), interfaceText = DBus.Utf8(interfaceName), memberText = DBus.Utf8(member);
        nint signature = DBus.dbus_message_new_signal(pathText, interfaceText, memberText);
        DBus.Free(pathText);
        DBus.Free(interfaceText);
        DBus.Free(memberText);
        _writer.Begin(signature);
        _writer.String(detail);
        _writer.Int32(detail1);
        _writer.Int32(detail2);
        switch (variant)
        {
            case 's':
                _writer.VariantString((string)value!);
                break;
            case 'd':
                _writer.VariantDouble((double)value!);
                break;
            case 'r':
                {
                    (string? bus, string? objectPath) = ((string, string))value!;
                    _writer.VariantReference(bus, objectPath);
                    break;
                }
            default:
                _writer.VariantInt32(0);
                break;
        }

        _writer.EmptyArray("{sv}");
        DBus.dbus_connection_send(_connection, signature, null);
        DBus.dbus_message_unref(signature);
        EventsSent++;
        if (_trace)
        {
            Console.Error.WriteLine($"[gpu-cs] accessibility: event {member}:{detail} {detail1} {detail2} on {path}");
        }
    }

    private void State(View view, int index, string state, bool on) =>
        Emit(PathOf(view, index), EventObject, "StateChanged", state, on ? 1 : 0, 0, 'i', null);

    private void AnnounceActive()
    {
        View view = _published ?? BuildView();
        int now = ActiveFrameNow, before = _activeFrameSent;
        _activeFrameSent = now;
        if (view.Nodes.Count == 0)
        {
            return;
        }

        if (view.Index.TryGetValue(before, out int was) && before != now)
        {
            WindowActivation(view, was, false);
        }
        else if (before == int.MinValue && now < 0)
        {
            WindowActivation(view, 0, false); // a newcomer learns no window is active
        }

        if (now >= 0 && view.Index.TryGetValue(now, out int active))
        {
            WindowActivation(view, active, true);
        }
    }

    private void WindowActivation(View view, int index, bool active)
    {
        string member = active ? "Activate" : "Deactivate";
        Emit(PathOf(view, index), "org.a11y.atspi.Event.Window", member, "", 0, 0, 's', NameOf(view.Nodes[index]));
        State(view, index, "active", active);
    }

    // Everything that differs between two reads of the tree, as the events a screen reader follows.
    private void Announce(View old, View now)
    {
        AnnounceRemoved(old, now);
        AnnounceAdded(old, now);
        AnnounceFocus(old, now);
        AnnounceActiveOption(old, now);
        AnnounceChanged(old, now);
    }

    // Removed subtrees, reported at their top (a closed menu is one removal, not one per item).
    private void AnnounceRemoved(View old, View now)
    {
        for (int j = 0; j < old.Nodes.Count; j++)
        {
            SemanticNode removed = old.Nodes[j];
            if (now.Index.ContainsKey(removed.VisualId))
            {
                continue;
            }

            if (removed.Parent < 0)
            {
                // A window closed.
                Emit(RootPath, EventObject, "ChildrenChanged", "remove",
                    old.IndexInParent[j], 0, 'r', (BusName, PathOf(old, j)));
                continue;
            }

            if (!now.Index.ContainsKey(old.Nodes[removed.Parent].VisualId))
            {
                continue;
            }

            Emit(PathOf(now, now.Index[old.Nodes[removed.Parent].VisualId]), EventObject, "ChildrenChanged", "remove",
                old.IndexInParent[j], 0, 'r', (BusName, PathOf(old, j)));
        }
    }

    // Added subtrees, reported at their top, and what is said of a live region added.
    private void AnnounceAdded(View old, View now)
    {
        for (int index = 0; index < now.Nodes.Count; index++)
        {
            SemanticNode node = now.Nodes[index];
            if (old.Index.ContainsKey(node.VisualId))
            {
                continue;
            }

            if (node.Parent < 0)
            {
                // A window opened.
                Emit(RootPath, EventObject, "ChildrenChanged", "add",
                    now.IndexInParent[index], 0, 'r', (BusName, PathOf(now, index)));
                continue;
            }

            if (old.Index.ContainsKey(now.Nodes[node.Parent].VisualId))
            {
                Emit(PathOf(now, node.Parent), EventObject, "ChildrenChanged", "add",
                    now.IndexInParent[index], 0, 'r', (BusName, PathOf(now, index)));
            }

            if (IsLive(now, index))
            {
                AnnounceLive(now, index);
            }
        }
    }

    private void AnnounceFocus(View old, View now)
    {
        int oldFocus = old.Focused >= 0 ? old.Nodes[old.Focused].VisualId : -1;
        int newFocus = now.Focused >= 0 ? now.Nodes[now.Focused].VisualId : -1;
        if (oldFocus != newFocus)
        {
            if (oldFocus > 0 && now.Index.TryGetValue(oldFocus, out int was))
            {
                State(now, was, "focused", false);
            }

            if (newFocus > 0)
            {
                State(now, now.Focused, "focused", true);
            }
        }
    }

    // The suggestion the keyboard is on, in a combo box whose text keeps the focus: announced from the combo box.
    private void AnnounceActiveOption(View old, View now)
    {
        int oldActive = ActiveOption(old, out _), newActive = ActiveOption(now, out int combo);
        if (newActive >= 0 && (oldActive < 0 || old.Nodes[oldActive].VisualId != now.Nodes[newActive].VisualId))
        {
            Emit(PathOf(now, combo), EventObject, "ActiveDescendantChanged", "",
                0, 0, 'r', (BusName, PathOf(now, newActive)));
        }
    }

    // Changes to elements in both: names, states, values and text.
    private void AnnounceChanged(View old, View now)
    {
        for (int index = 0; index < now.Nodes.Count; index++)
        {
            SemanticNode node = now.Nodes[index];
            if (!old.Index.TryGetValue(node.VisualId, out int oldIndex))
            {
                continue;
            }

            SemanticNode before = old.Nodes[oldIndex];
            if (ReferenceEquals(before, node) || before == node)
            {
                continue;
            }

            string path = PathOf(now, index);
            if (before.Name != node.Name)
            {
                Emit(path, EventObject, "PropertyChange", "accessible-name", 0, 0, 's', NameOf(node));
            }

            if (before.Description != node.Description)
            {
                Emit(path, EventObject, "PropertyChange", "accessible-description", 0, 0, 's', node.Description);
            }

            AnnounceStates(now, index, before, node);
            AnnounceValue(path, before, node);
            AnnounceText(path, before, node);
        }
    }

    private void AnnounceStates(View now, int index, SemanticNode before, SemanticNode node)
    {
        if (before.Is(SemanticState.Checked) != node.Is(SemanticState.Checked))
        {
            State(now, index, "checked", node.Is(SemanticState.Checked));
        }

        if (before.Is(SemanticState.Selected) != node.Is(SemanticState.Selected))
        {
            State(now, index, "selected", node.Is(SemanticState.Selected));
        }

        if (before.Is(SemanticState.Expanded) != node.Is(SemanticState.Expanded))
        {
            State(now, index, "expanded", node.Is(SemanticState.Expanded));
            State(now, index, "collapsed", !node.Is(SemanticState.Expanded));
        }

        if (before.Is(SemanticState.Visible) != node.Is(SemanticState.Visible))
        {
            State(now, index, "showing", node.Is(SemanticState.Visible));
        }

        if (before.Is(SemanticState.Disabled) != node.Is(SemanticState.Disabled))
        {
            State(now, index, "enabled", !node.Is(SemanticState.Disabled));
            State(now, index, "sensitive", !node.Is(SemanticState.Disabled));
        }

        if (before.Is(SemanticState.Busy) != node.Is(SemanticState.Busy))
        {
            State(now, index, "busy", node.Is(SemanticState.Busy));
        }

        if (before.Is(SemanticState.Invalid) != node.Is(SemanticState.Invalid))
        {
            State(now, index, "invalid-entry", node.Is(SemanticState.Invalid));
        }
    }

    private void AnnounceValue(string path, SemanticNode before, SemanticNode node)
    {
        bool hasValue = node.Role is Role.Slider or Role.ProgressBar or Role.Separator or Role.SpinButton;
        if (hasValue && before.Value != node.Value)
        {
            bool parsed = double.TryParse(
                node.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number);
            double value = parsed ? number : 0.0;
            Emit(path, EventObject, "PropertyChange", "accessible-value", 0, 0, 'd', value);
        }
    }

    // An edit to a field's text, its caret moved, its selection changed, or a selection in static text.
    private void AnnounceText(string path, SemanticNode before, SemanticNode node)
    {
        if (IsEntry(node.Role))
        {
            string oldText = before.Value ?? "", newText = node.Value ?? "";
            if (oldText != newText)
            {
                AnnounceEdit(path, oldText, newText);
            }

            if (before.Caret != node.Caret || oldText != newText)
            {
                if (node.Caret >= 0)
                {
                    Emit(path, EventObject, "TextCaretMoved", "", CodePoints(newText, node.Caret), 0, 'i', null);
                }
            }

            if (before.Anchor != node.Anchor || (before.Caret != node.Caret && node.Caret != node.Anchor))
            {
                Emit(path, EventObject, "TextSelectionChanged", "", 0, 0, 'i', null);
            }
        }
        else if (node.Role == Role.Text && (before.Anchor != node.Anchor || before.Caret != node.Caret))
        {
            Emit(path, EventObject, "TextSelectionChanged", "", 0, 0, 'i', null);
        }
    }

    // The selected option inside the combo box that holds the focus (not on the option itself), or -1.
    private static int ActiveOption(View view, out int combo)
    {
        combo = -1;
        if (view.Focused < 0 || view.Nodes[view.Focused].Role == Role.Option)
        {
            return -1;
        }

        for (int ancestor = view.Focused; ancestor >= 0; ancestor = view.Nodes[ancestor].Parent)
        {
            if (view.Nodes[ancestor].Role == Role.ComboBox)
            {
                combo = ancestor;
                break;
            }
        }

        if (combo < 0)
        {
            return -1;
        }

        for (int index = combo + 1; index < view.Nodes.Count; index++)
        {
            if (view.Nodes[index].Role != Role.Option || !view.Nodes[index].Is(SemanticState.Selected))
            {
                continue;
            }

            for (int ancestor = view.Nodes[index].Parent; ancestor >= 0; ancestor = view.Nodes[ancestor].Parent)
            {
                if (ancestor == combo)
                {
                    return index;
                }
            }
        }

        return -1;
    }

    // A toast, a banner, or an alert that doesn't take the focus (a message box does: its focus is what is read).
    private static bool IsLive(View view, int index)
    {
        Role role = view.Nodes[index].Role;
        if (role is Role.Notification or Role.Status)
        {
            return true;
        }

        if (role != Role.Alert)
        {
            return false;
        }

        for (int ancestor = view.Focused; ancestor >= 0; ancestor = view.Nodes[ancestor].Parent)
        {
            if (ancestor == index)
            {
                return false;
            }
        }

        return true;
    }

    // Read out without moving the focus: "showing" (what Orca presents notifications and alerts on) and an
    // Announcement with the text, polite for a status, assertive for an alert.
    private void AnnounceLive(View view, int index)
    {
        SemanticNode node = view.Nodes[index];
        State(view, index, "showing", true);
        string text = node.Description.Length > 0 ? node.Name + ". " + node.Description : node.Name;
        if (text.Length > 0)
        {
            Emit(PathOf(view, index), EventObject, "Announcement", "", node.Role == Role.Alert ? 2 : 1, 0, 's', text);
        }
    }

    // A text change as one delete and one insert around the common prefix and suffix (typing one letter is one insert).
    private void AnnounceEdit(string path, string before, string after)
    {
        int prefix = 0, max = Math.Min(before.Length, after.Length);
        while (prefix < max && before[prefix] == after[prefix])
        {
            prefix++;
        }

        if (prefix > 0 && char.IsHighSurrogate(before[prefix - 1]))
        {
            prefix--;
        }

        int suffix = 0;
        while (suffix < max - prefix && before[^(suffix + 1)] == after[^(suffix + 1)])
        {
            suffix++;
        }

        if (suffix > 0 && char.IsLowSurrogate(before[^suffix]))
        {
            suffix--;
        }

        string removed = before[prefix..(before.Length - suffix)], inserted = after[prefix..(after.Length - suffix)];
        int at = CodePoints(before, prefix);
        if (removed.Length > 0)
        {
            Emit(path, EventObject, "TextChanged", "delete", at, CodePoints(removed, removed.Length), 's', removed);
        }

        if (inserted.Length > 0)
        {
            Emit(path, EventObject, "TextChanged", "insert", at, CodePoints(inserted, inserted.Length), 's', inserted);
        }
    }
}
