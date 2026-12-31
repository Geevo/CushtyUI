using System.Runtime.Versioning;
using CushtyUI.DesktopBus;
using CushtyUI.Platform;
using CushtyUI.Platform.Wayland;

namespace CushtyUI.Hosting.Tray;

/// <summary>
/// One icon as Linux desktops show it, <c>org.kde.StatusNotifierItem</c>: an object on a connection of its own, as the
/// desktop drops an icon only when the connection it came on closes. The desktop asks it for its picture and name and
/// tells it of a click; its menu is a <see cref="DBusMenu"/> beside it. Answered on the app's thread.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed class StatusNotifierItem(DBusConnection bus, TrayEntry entry, string id) : IDisposable
{
    /// <summary>Where on its connection it is.</summary>
    public const string Path = "/StatusNotifierItem";
    /// <summary>The interface it is asked by.</summary>
    public const string Interface = "org.kde.StatusNotifierItem";

    private const string UnknownMethod = "org.freedesktop.DBus.Error.UnknownMethod";
    private const string PixmapSignature = "a(iiay)", ToolTipSignature = "(sa(iiay)ss)";

    // Pixels a side: a panel takes the nearest to its own size, on an ordinary screen or a dense one.
    private static readonly int[] Sizes = [22, 32, 44, 64];

    private static readonly string[] Properties =
    [
        "Category", "Id", "Title", "Status", "WindowId", "IconName", "IconPixmap", "OverlayIconName",
        "AttentionIconName", "ToolTip", "ItemIsMenu", "Menu",
    ];

    private readonly DBusMenu _menu = new(entry);
    private readonly DBusWriter _writer = new();
    private readonly DBusReader _reader = new();
    private TrayLook _look = entry.Look;
    private ColorF _ink;
    private bool _registered;

    /// <summary>Its connection, to wait on.</summary>
    public DBusConnection Bus => bus;

    /// <summary>
    /// What it looks like now, one in one colour drawn in <paramref name="ink"/>: a desktop that knows of it is told
    /// what to ask again.
    /// </summary>
    public void Show(TrayLook look, ColorF ink)
    {
        DBusMessage? menuChanged = _menu.Refresh();
        bool renamed = look.Name != _look.Name;
        // With nothing else different it is shown again for its picture, which has loaded.
        bool redrawn = look with { Name = _look.Name } != _look || ink != _ink || (menuChanged == null && !renamed);
        (_look, _ink) = (look, ink);
        if (!_registered)
        {
            return;
        }

        if (menuChanged != null)
        {
            bus.Send(menuChanged);
        }

        if (redrawn)
        {
            bus.Send(DBusMessage.Signal(Path, Interface, "NewIcon"));
        }

        if (renamed)
        {
            bus.Send(DBusMessage.Signal(Path, Interface, "NewTitle"));
            bus.Send(DBusMessage.Signal(Path, Interface, "NewToolTip"));
        }
    }

    /// <summary>Tells the desktop's watcher of it.</summary>
    public void Register()
    {
        var call = DBusMessage.MethodCall(
            LinuxTray.Watcher, LinuxTray.WatcherPath, LinuxTray.Watcher, "RegisterStatusNotifierItem");
        _writer.Begin(call);
        _writer.String(bus.UniqueName);
        bus.Send(call);
        _registered = true;
    }

    /// <summary>Answers what the desktop has asked; false once the connection is closed.</summary>
    public bool Pump()
    {
        bool open = bus.ReadAvailable();
        while (bus.TryTake(out DBusMessage message))
        {
            if (message.Kind != DBusMessageKind.MethodCall)
            {
                continue;
            }

            DBusMessage answer = Answer(message);
            if (!message.NoReplyExpected)
            {
                bus.Send(answer);
            }
        }

        return open;
    }

    public void Dispose() => bus.Dispose();

    private DBusMessage Answer(DBusMessage call)
    {
        try
        {
            return call.Path == DBusMenu.Path ? _menu.Answer(call) : AnswerItem(call);
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException)
        {
            return DBusMessage.Error(call, "org.freedesktop.DBus.Error.InvalidArgs", error.Message);
        }
    }

    private DBusMessage AnswerItem(DBusMessage call)
    {
        _reader.Begin(call);
        var answer = DBusMessage.MethodReturn(call);
        _writer.Begin(answer);
        switch (call.Member)
        {
            // With no command the desktop opens the menu, as it does where a click isn't answered.
            case "Activate" when _look.Clicks:
                entry.Click();
                return answer;

            // Comes before the click: what lets the app bring its window in front, on Wayland.
            case "ProvideXdgActivationToken":
                WaylandWindow.GivenToken = _reader.String();
                return answer;

            case "SecondaryActivate" or "Scroll":
                return answer;

            case "Get" when call.Interface == "org.freedesktop.DBus.Properties":
                _reader.String(); // the interface, the one there is
                string name = _reader.String();
                return WriteProperty(name)
                    ? answer
                    : DBusMessage.Error(call, "org.freedesktop.DBus.Error.UnknownProperty", $"no property {name}");

            case "GetAll" when call.Interface == "org.freedesktop.DBus.Properties":
                _writer.Open(DBusType.Array, "{sv}");
                foreach (string property in Properties)
                {
                    _writer.Open(DBusType.DictEntry);
                    _writer.String(property);
                    WriteProperty(property);
                    _writer.Close();
                }

                _writer.Close();
                return answer;

            default:
                return DBusMessage.Error(call, UnknownMethod, $"no method {call.Member}");
        }
    }

    private bool WriteProperty(string name)
    {
        switch (name)
        {
            case "Category":
                _writer.VariantString("ApplicationStatus");
                return true;

            case "Id":
                _writer.VariantString(id);
                return true;

            case "Title":
                _writer.VariantString(_look.Name);
                return true;

            case "Status":
                _writer.VariantString("Active");
                return true;

            case "WindowId":
                _writer.VariantInt32(0);
                return true;

            case "IconName" or "OverlayIconName" or "AttentionIconName":
                _writer.VariantString("");
                return true;

            case "IconPixmap":
                _writer.Open(DBusType.Variant, PixmapSignature);
                WritePictures();
                _writer.Close();
                return true;

            case "ToolTip":
                _writer.Open(DBusType.Variant, ToolTipSignature);
                _writer.Open(DBusType.Struct);
                _writer.String("");
                _writer.EmptyArray("(iiay)");
                _writer.String(_look.Name);
                _writer.String("");
                _writer.Close();
                _writer.Close();
                return true;

            case "ItemIsMenu":
                _writer.VariantBool(!_look.Clicks);
                return true;

            case "Menu":
                _writer.Open(DBusType.Variant, "o");
                _writer.ObjectPath(DBusMenu.Path);
                _writer.Close();
                return true;

            default:
                return false;
        }
    }

    // Each size as its width, height and pixels, alpha first.
    private void WritePictures()
    {
        _writer.Open(DBusType.Array, "(iiay)");
        foreach (int size in Sizes)
        {
            byte[] pixels = _look.Draw(size, _ink);
            _writer.Open(DBusType.Struct);
            _writer.Int32(size);
            _writer.Int32(size);
            _writer.Open(DBusType.Array, "y");
            for (int at = 0; at < pixels.Length; at += 4)
            {
                _writer.Byte(pixels[at + 3]);
                _writer.Byte(pixels[at]);
                _writer.Byte(pixels[at + 1]);
                _writer.Byte(pixels[at + 2]);
            }

            _writer.Close();
            _writer.Close();
        }

        _writer.Close();
    }
}
