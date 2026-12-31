using CushtyUI.DesktopBus;
using CushtyUI.Platform;

namespace CushtyUI.Hosting.Tray;

/// <summary>
/// A tray icon's menu as Linux desktops ask for it, <c>com.canonical.dbusmenu</c>: each entry has a number, kept while
/// it stays in its place, and the desktop asks for the entries, draws them and says which was chosen. The icon's own
/// menu is read from the app when its page changes it, one inside it each time the desktop is about to show it.
/// </summary>
internal sealed class DBusMenu(ISystemMenu menu)
{
    /// <summary>Where the icon's connection has it.</summary>
    public const string Path = "/MenuBar";
    /// <summary>The interface it is asked by.</summary>
    public const string Interface = "com.canonical.dbusmenu";

    private const string PropertiesSignature = "{sv}", RowSignature = "(ia{sv}av)";
    private const int DeepestMenu = 6; // of menus inside menus: each nests a message further, which has an end
    private const string UnknownMethod = "org.freedesktop.DBus.Error.UnknownMethod";
    private const string InvalidArgs = "org.freedesktop.DBus.Error.InvalidArgs";

    // An entry the desktop was told of, or the line before one. The menu it opens is at its own path.
    private sealed class Row
    {
        public required int Id;
        public required int[] Menu; // the path of the menu it is in
        public int Index;
        public SystemMenuItem Item;
        public bool IsSeparator;
        public IReadOnlyList<SystemMenuItem>? Read; // what the menu it opens held, once asked for
        public bool IsStale; // the menu it is in has been read since: what it opens may be different too
        public List<Row> Children = [];

        public int[] Opens => Id == 0 ? [] : [.. Menu, Index];
        public bool HasMenu => Id == 0 || (Item.HasMenu && !IsSeparator);
    }

    private readonly Row _root = new() { Id = 0, Menu = [] };
    private readonly Dictionary<int, Row> _rows = [];
    private readonly Dictionary<(int Parent, int Index, bool Separator), int> _ids = [];
    private readonly DBusWriter _writer = new();
    private readonly DBusReader _reader = new();
    private uint _revision = 1;

    /// <summary>
    /// Reads the icon's own menu again: the signal to send when it changed, null when it is as it was.
    /// </summary>
    public DBusMessage? Refresh()
    {
        if (!Read(_root))
        {
            return null;
        }

        var changed = DBusMessage.Signal(Path, Interface, "LayoutUpdated");
        _writer.Begin(changed);
        _writer.UInt32(_revision);
        _writer.Int32(0);
        return changed;
    }

    /// <summary>The answer to a call of the desktop's to the menu.</summary>
    public DBusMessage Answer(DBusMessage call)
    {
        _reader.Begin(call);
        var answer = DBusMessage.MethodReturn(call);
        _writer.Begin(answer);
        switch (call.Interface, call.Member)
        {
            case (_, "GetLayout"):
                int parent = _reader.Int32(), depth = _reader.Int32();
                if (Find(parent) is not { } row)
                {
                    return DBusMessage.Error(call, InvalidArgs, $"no menu entry {parent}");
                }

                ReadUnread(row, depth);
                _writer.UInt32(_revision);
                WriteRow(row, depth);
                return answer;

            case (_, "GetGroupProperties"):
                WriteEach(Ids(), static (menu, row) => menu.WriteProperties(row));
                return answer;

            case (_, "GetProperty"):
                Row? asked = Find(_reader.Int32());
                return asked != null && WriteProperty(asked, _reader.String())
                    ? answer
                    : DBusMessage.Error(call, InvalidArgs, "no such property");

            case (_, "Event"):
                Happened();
                return answer;

            case (_, "EventGroup"):
                _reader.Enter();
                while (_reader.Type == DBusType.Struct)
                {
                    _reader.Enter();
                    Happened();
                    _reader.Leave();
                }

                _writer.EmptyArray("i");
                return answer;

            case (_, "AboutToShow"):
                _writer.Bool(AboutToShow(_reader.Int32()));
                return answer;

            case (_, "AboutToShowGroup"):
                List<int> changed = Ids().FindAll(AboutToShow);
                _writer.Open(DBusType.Array, "i");
                changed.ForEach(_writer.Int32);
                _writer.Close();
                _writer.EmptyArray("i");
                return answer;

            case ("org.freedesktop.DBus.Properties", "Get"):
                _reader.String(); // the interface, the one there is
                return WriteOwn(_reader.String())
                    ? answer
                    : DBusMessage.Error(call, InvalidArgs, "no such property");

            case ("org.freedesktop.DBus.Properties", "GetAll"):
                _writer.Open(DBusType.Array, PropertiesSignature);
                foreach (string name in (ReadOnlySpan<string>)["Version", "TextDirection", "Status", "IconThemePath"])
                {
                    _writer.Open(DBusType.DictEntry);
                    _writer.String(name);
                    WriteOwn(name);
                    _writer.Close();
                }

                _writer.Close();
                return answer;

            default:
                return DBusMessage.Error(call, UnknownMethod, $"no method {call.Member}");
        }
    }

    // Reading the app's menus -------------------------------------------------------------------------------------

    private Row? Find(int id)
    {
        if (id == 0)
        {
            return _root;
        }

        return _rows.GetValueOrDefault(id);
    }

    // The entries of the menu a row opens, read from the app: true when they differ from those the desktop has.
    private bool Read(Row row)
    {
        row.IsStale = false;
        IReadOnlyList<SystemMenuItem> items = menu.Items(row.Opens);
        if (row.Read != null && row.Read.SequenceEqual(items))
        {
            return false;
        }

        // What the desktop shows of a menu inside it may still be chosen from, till it has asked again.
        Dictionary<int, Row> before = row.Children.ToDictionary(static child => child.Id);
        row.Read = items;
        row.Children = [];
        int[] path = row.Opens;
        for (int index = 0; index < items.Count; index++)
        {
            if (items[index].AfterSeparator)
            {
                row.Children.Add(new Row { Id = IdOf(row.Id, index, true), Menu = path, IsSeparator = true });
            }

            int id = IdOf(row.Id, index, false);
            if (before.TryGetValue(id, out Row? same) && same.Item.Name == items[index].Name)
            {
                before.Remove(id);
                (same.Item, same.IsStale) = (items[index], true);
                row.Children.Add(same);
                continue;
            }

            row.Children.Add(new Row { Id = id, Menu = path, Index = index, Item = items[index] });
        }

        foreach (Row gone in before.Values)
        {
            Forget(gone);
        }

        row.Children.ForEach(child => _rows[child.Id] = child);
        _revision++;
        return true;
    }

    private void Forget(Row row)
    {
        _rows.Remove(row.Id);
        row.Children.ForEach(Forget);
    }

    private int IdOf(int parent, int index, bool separator)
    {
        (int, int, bool) place = (parent, index, separator);
        if (!_ids.TryGetValue(place, out int id))
        {
            id = _ids.Count + 1;
            _ids[place] = id;
        }

        return id;
    }

    // Reads what an answer of so many levels (-1 for all) shows and hasn't been read.
    private void ReadUnread(Row row, int depth, int level = 0)
    {
        if (depth == 0 || level == DeepestMenu || !row.HasMenu)
        {
            return;
        }

        if (row.Read == null || row.IsStale)
        {
            Read(row);
        }

        row.Children.ForEach(child => ReadUnread(child, depth - 1, level + 1));
    }

    private bool AboutToShow(int id) => Find(id) is { HasMenu: true } row && Read(row);

    // An event's number, name, data and time: the one that does something is a click.
    private void Happened()
    {
        Row? row = Find(_reader.Int32());
        bool clicked = _reader.String() == "clicked";
        if (clicked && row is { Id: not 0, IsSeparator: false })
        {
            menu.Choose(row.Menu, row.Index, row.Item.Name);
        }
    }

    // Writing them ------------------------------------------------------------------------------------------------

    private void WriteRow(Row row, int depth, int level = 0)
    {
        _writer.Open(DBusType.Struct);
        _writer.Int32(row.Id);
        WriteProperties(row);
        _writer.Open(DBusType.Array, "v");
        if (depth != 0 && level < DeepestMenu)
        {
            foreach (Row child in row.Children)
            {
                _writer.Open(DBusType.Variant, RowSignature);
                WriteRow(child, depth - 1, level + 1);
                _writer.Close();
            }
        }

        _writer.Close();
        _writer.Close();
    }

    // The entries asked about, all of them for none: a(i...), each its number and what write adds.
    private void WriteEach(List<int> ids, Action<DBusMenu, Row> write)
    {
        _writer.Open(DBusType.Array, "(ia{sv})");
        foreach (int id in ids.Count > 0 ? ids : [0, .. _rows.Keys])
        {
            if (Find(id) is { } row)
            {
                _writer.Open(DBusType.Struct);
                _writer.Int32(id);
                write(this, row);
                _writer.Close();
            }
        }

        _writer.Close();
    }

    private List<int> Ids()
    {
        List<int> ids = [];
        _reader.Enter();
        while (_reader.Type == DBusType.Int32)
        {
            ids.Add(_reader.Int32());
        }

        _reader.Leave();
        return ids;
    }

    private static readonly string[] Properties =
        ["type", "label", "enabled", "toggle-type", "toggle-state", "children-display", "shortcut"];

    private void WriteProperties(Row row)
    {
        _writer.Open(DBusType.Array, PropertiesSignature);
        foreach (string name in Properties)
        {
            if (Has(row, name))
            {
                _writer.Open(DBusType.DictEntry);
                _writer.String(name);
                WriteProperty(row, name);
                _writer.Close();
            }
        }

        _writer.Close();
    }

    // Whether a property isn't at the value the desktop takes it to have when it isn't told.
    private static bool Has(Row row, string name) => name switch
    {
        "type" => row.IsSeparator,
        "children-display" => row.HasMenu,
        _ when row.IsSeparator || row.Id == 0 => false,
        "label" => true,
        "enabled" => !row.Item.Enabled,
        "toggle-type" or "toggle-state" => row.Item.Kind is SystemMenuKind.Check or SystemMenuKind.Radio,
        "shortcut" => !row.Item.Shortcut.IsNone,
        _ => false,
    };

    private bool WriteProperty(Row row, string name)
    {
        switch (name)
        {
            case "type":
                _writer.VariantString(row.IsSeparator ? "separator" : "standard");
                return true;

            case "label":
                // One underline marks the letter after it.
                _writer.VariantString((row.Item.Name ?? "").Replace("_", "__"));
                return true;

            case "enabled":
                _writer.VariantBool(row.Id == 0 || row.IsSeparator || row.Item.Enabled);
                return true;

            case "visible":
                _writer.VariantBool(true);
                return true;

            case "toggle-type":
                _writer.VariantString(row.Item.Kind switch
                {
                    SystemMenuKind.Check => "checkmark",
                    SystemMenuKind.Radio => "radio",
                    _ => "",
                });
                return true;

            case "toggle-state":
                _writer.VariantInt32(row.Item.Checked ? 1 : 0);
                return true;

            case "children-display":
                _writer.VariantString(row.HasMenu ? "submenu" : "");
                return true;

            case "shortcut":
                WriteShortcut(row.Item.Shortcut);
                return true;

            default:
                return false;
        }
    }

    // One chord, as its modifiers' names and its key's.
    private void WriteShortcut(KeyChord shortcut)
    {
        _writer.Open(DBusType.Variant, "aas");
        _writer.Open(DBusType.Array, "as");
        if (!shortcut.IsNone)
        {
            _writer.Open(DBusType.Array, "s");
            foreach ((KeyModifiers modifier, string name) in (ReadOnlySpan<(KeyModifiers, string)>)
                [
                    (KeyModifiers.Ctrl, "Control"), (KeyModifiers.Alt, "Alt"),
                    (KeyModifiers.Shift, "Shift"), (KeyModifiers.Meta, "Super"),
                ])
            {
                if ((shortcut.Modifiers & modifier) != 0)
                {
                    _writer.String(name);
                }
            }

            _writer.String(Keys.Name(shortcut.Key));
            _writer.Close();
        }

        _writer.Close();
        _writer.Close();
    }

    private bool WriteOwn(string name)
    {
        switch (name)
        {
            case "Version":
                _writer.VariantUInt32(3);
                return true;

            case "TextDirection":
                _writer.VariantString("ltr");
                return true;

            case "Status":
                _writer.VariantString("normal");
                return true;

            case "IconThemePath":
                _writer.Open(DBusType.Variant, "as");
                _writer.EmptyArray("s");
                _writer.Close();
                return true;

            default:
                return false;
        }
    }
}
