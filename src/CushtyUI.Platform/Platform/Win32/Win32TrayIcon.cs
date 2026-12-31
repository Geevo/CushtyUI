using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace CushtyUI.Platform.Win32;

/// <summary>
/// An icon in the taskbar's notification area, with a window of its own, never shown, that hears what is done to it:
/// a left click (or Enter on it) runs <c>click</c>, or opens the menu where it has none to run; a right click opens
/// the menu, which Windows draws, light or dark as the system is. It is put back when the taskbar restarts, and drawn
/// again when the taskbar's scale or colour changes. On the app's thread, as its windows are.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class Win32TrayIcon : IDisposable
{
    private const uint Clicked = 0x8001; // WM_APP + 1, of our own choosing
    private const uint IconId = 1; // the one icon of its window
    private const int SettingsTimer = 1, MenuTimer = 2;
    private const int MenuTickMs = 30; // how often the app runs while a menu holds the thread

    // Shell_NotifyIcon: what to do, and which parts of the data are set.
    private const uint Add = 0, Modify = 1, Delete = 2, SetFocus = 3, SetVersion = 4;
    private const uint HasMessage = 1, HasIcon = 2, HasTip = 4, ShowTip = 0x80;
    private const uint Version4 = 4; // events in the low word of lParam, and where in wParam

    private const uint MenuSeparator = 0x800, MenuGrayed = 1, MenuChecked = 8, MenuPopup = 0x10; // MF_*

    private static readonly Dictionary<nint, Win32TrayIcon> Icons = [];
    private static ushort s_class;
    private static uint s_taskbarCreated;

    private readonly ISystemMenu _menu;
    private readonly Action _click;
    private readonly nint _window;
    private TrayLook? _look;
    private (int Size, bool Light) _drawnFor;
    private nint _icon;
    private bool _added, _disposed;
    private uint _lastKeyTime;
    private uint? _lastClickTime; // of the last click that ran the command

    // While the menu is open: each popup's path, those filled as they open, and what each command's number stands for.
    private readonly Dictionary<nint, int[]> _paths = [];
    private readonly List<(int[] Path, int Item, string Name)> _commands = [];
    private bool _menuOpen;

    public Win32TrayIcon(ISystemMenu menu, Action click)
    {
        (_menu, _click) = (menu, click);
        RegisterClass();
        fixed (char* title = "")
        {
            // A window of the desktop's, not a message-only one, which wouldn't hear the taskbar restart.
            _window = Win32.CreateWindowExW(
                0, s_class, title, 0, 0, 0, 0, 0, 0, 0, Win32.GetModuleHandleW(null), 0);
        }

        if (_window == 0)
        {
            throw new InvalidOperationException($"CreateWindowExW failed: error {Marshal.GetLastPInvokeError()}");
        }

        Icons[_window] = this;
        Win32DarkMenus.Allow(_window);
        Win32DarkMenus.UseColours(_window, Win32Window.SystemTheme == SystemTheme.Dark);
    }

    /// <summary>The window that hears it (tests).</summary>
    internal nint Window => _window;

    /// <summary>Whether the taskbar has it.</summary>
    internal bool IsShown => _added;

    /// <summary>Puts it in the notification area, or changes the one there.</summary>
    public void Show(TrayLook look)
    {
        _look = look;
        Put();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        TakeOut();
        if (_menuOpen)
        {
            Win32.EndMenu(); // the window goes once the menu it is open for has
            return;
        }

        Destroy();
    }

    private void Destroy()
    {
        Icons.Remove(_window);
        Win32.DestroyWindow(_window);
        if (_icon != 0)
        {
            Win32.DestroyIcon(_icon);
            _icon = 0;
        }
    }

    // The icon at the taskbar's scale and, in one colour, black or white as its text is.
    private void Put()
    {
        _drawnFor = Taskbar();
        ColorF ink = _drawnFor.Light ? new ColorF(0, 0, 0) : new ColorF(1, 1, 1);
        nint before = _icon;
        _icon = Win32Icon.Create(_drawnFor.Size, _drawnFor.Size, _look!.Draw(_drawnFor.Size, ink));
        Tell();
        if (before != 0)
        {
            Win32.DestroyIcon(before); // the taskbar keeps a copy of what it was told
        }
    }

    /// <summary>The taskbar, 0 while there is none.</summary>
    internal static nint TaskbarWindow
    {
        get
        {
            fixed (char* name = "Shell_TrayWnd")
            {
                return Win32.FindWindowW(name, null);
            }
        }
    }

    private static (int Size, bool Light) Taskbar()
    {
        const int SmallIconWidth = 49; // SM_CXSMICON
        nint taskbar = TaskbarWindow;
        uint dpi = taskbar == 0 ? 0 : Win32.GetDpiForWindow(taskbar);
        int size = Win32.GetSystemMetricsForDpi(SmallIconWidth, dpi == 0 ? Win32.GetDpiForSystem() : dpi);
        return (size, Win32Window.ReadPersonalization("SystemUsesLightTheme") is > 0);
    }

    private void Tell()
    {
        NotifyIcon data = Data();
        data.Flags = HasMessage | HasIcon | HasTip | ShowTip;
        data.CallbackMessage = Clicked;
        data.Icon = _icon;
        ReadOnlySpan<char> name = _look!.Name;
        name = name[..Math.Min(name.Length, NotifyIcon.TipLength - 1)];
        name.CopyTo(new Span<char>(data.Tip, NotifyIcon.TipLength));
        if (_added && Win32.Shell_NotifyIconW(Modify, &data) != 0)
        {
            return;
        }

        // Not there yet, or gone with a taskbar that has restarted. No taskbar takes it as Windows starts up: it says
        // when it's ready.
        _added = Win32.Shell_NotifyIconW(Add, &data) != 0;
        data.Version = Version4;
        Win32.Shell_NotifyIconW(SetVersion, &data);
    }

    // Its window stays, to put it back or to be closed.
    internal void TakeOut()
    {
        if (_added)
        {
            NotifyIcon data = Data();
            Win32.Shell_NotifyIconW(Delete, &data);
            _added = false;
        }
    }

    private NotifyIcon Data() => new() { Size = (uint)sizeof(NotifyIcon), Window = _window, Id = IconId };

    private static void RegisterClass()
    {
        if (s_class != 0)
        {
            return;
        }

        fixed (char* created = "TaskbarCreated")
        {
            s_taskbarCreated = Win32.RegisterWindowMessageW(created);
        }

        fixed (char* name = "CushtyUI tray icon")
        {
            var windowClass = new WindowClass
            {
                Size = (uint)sizeof(WindowClass),
                Procedure = (nint)(delegate* unmanaged<nint, uint, nint, nint, nint>)&WindowProcedure,
                Instance = Win32.GetModuleHandleW(null),
                ClassName = (nint)name,
            };
            s_class = Win32.RegisterClassExW(&windowClass);
        }

        if (s_class == 0)
        {
            throw new InvalidOperationException($"RegisterClassExW failed: error {Marshal.GetLastPInvokeError()}");
        }
    }

    [UnmanagedCallersOnly]
    private static nint WindowProcedure(nint window, uint message, nint wParam, nint lParam)
    {
        try
        {
            if (Icons.TryGetValue(window, out Win32TrayIcon? icon) && icon.Handle(message, wParam, lParam))
            {
                return 0;
            }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"[cushtyui] tray icon: {error}"); // none may pass through Windows
        }

        return Win32.DefWindowProcW(window, message, wParam, lParam);
    }

    // True for a message that is this icon's alone; the rest go on to Windows too.
    private bool Handle(uint message, nint wParam, nint lParam)
    {
        const uint SettingChange = 0x1A, DisplayChange = 0x7E, TimerMessage = 0x113, MenuOpens = 0x117;
        const uint ScaleChanged = 0x2E0;
        switch (message)
        {
            case Clicked:
                OnIcon((uint)(lParam & 0xFFFF), (short)(wParam & 0xFFFF), (short)((wParam >> 16) & 0xFFFF));
                return true;

            case MenuOpens:
                if (Win32.GetMenuItemCount(wParam) == 0 && _paths.TryGetValue(wParam, out int[]? path))
                {
                    Fill(wParam, path);
                }

                return false;

            case TimerMessage when wParam == MenuTimer:
                if (WindowHooks.MenuPump?.Invoke() == false)
                {
                    Win32.EndMenu();
                }

                return true;

            case TimerMessage when wParam == SettingsTimer:
                Win32.KillTimer(_window, SettingsTimer);
                FollowTaskbar();
                return true;

            case SettingChange or DisplayChange or ScaleChanged:
                // The taskbar hears these too, and may not have acted on them yet.
                const uint SettleMs = 300;
                Win32.SetTimer(_window, SettingsTimer, SettleMs, 0);
                return false;
        }

        if (message == s_taskbarCreated && _look != null && !_disposed)
        {
            _added = false;
            Put();
        }

        return false;
    }

    private void FollowTaskbar()
    {
        Win32DarkMenus.UseColours(_window, Win32Window.SystemTheme == SystemTheme.Dark);
        if (_look != null && !_disposed && Taskbar() != _drawnFor)
        {
            Put();
        }
    }

    private void OnIcon(uint happened, int x, int y)
    {
        const uint Select = 0x400, KeySelect = 0x401, ContextMenu = 0x7B; // NIN_SELECT, NIN_KEYSELECT, WM_CONTEXTMENU
        if (happened == KeySelect)
        {
            const uint OnePressMs = 100; // Enter says it twice
            uint now = Win32.GetTickCount();
            bool again = now - _lastKeyTime < OnePressMs;
            _lastKeyTime = now;
            if (again)
            {
                return;
            }
        }

        bool selected = happened is Select or KeySelect;
        if (selected && _look is { Clicks: true })
        {
            if (happened == KeySelect || !IsSecondOfTwo())
            {
                _click();
            }
        }
        else if (selected || happened == ContextMenu)
        {
            OpenMenu(x, y);
        }
    }

    // Many double click these icons, and the second click would undo the first where a click shows and hides a window.
    private bool IsSecondOfTwo()
    {
        uint now = Win32.GetTickCount();
        if (now - _lastClickTime < Win32.GetDoubleClickTime())
        {
            return true;
        }

        _lastClickTime = now;
        return false;
    }

    private void OpenMenu(int x, int y)
    {
        const uint ReturnsCommand = 0x100, RightButton = 2, AboveThePoint = 0x20, LeftOfThePoint = 8; // TPM_*
        const int DropsToTheLeft = 40; // SM_MENUDROPALIGNMENT
        if (_menuOpen)
        {
            return;
        }

        nint menu = NewMenu([]);
        if (Win32.GetMenuItemCount(menu) == 0)
        {
            CloseMenus(menu);
            return;
        }

        uint flags = ReturnsCommand | RightButton | AboveThePoint;
        flags |= Win32.GetSystemMetrics(DropsToTheLeft) != 0 ? LeftOfThePoint : 0;
        _menuOpen = true;
        Win32Window.HoldForMenu(open: true);
        Win32.SetForegroundWindow(_window); // or a click elsewhere doesn't close it
        Win32.SetTimer(_window, MenuTimer, MenuTickMs, 0);
        int command = Win32.TrackPopupMenuEx(menu, flags, x, y, _window, 0);
        Win32.KillTimer(_window, MenuTimer);
        Win32Window.HoldForMenu(open: false);
        _menuOpen = false;
        if (command > 0)
        {
            (int[] path, int item, string name) = _commands[command - 1];
            _menu.Choose(path, item, name);
        }
        else if (_added)
        {
            NotifyIcon data = Data();
            Win32.Shell_NotifyIconW(SetFocus, &data); // the keyboard goes back to the icon it was on
        }

        CloseMenus(menu);
        if (_disposed)
        {
            Destroy();
        }
    }

    // A menu's own go with it.
    internal void CloseMenus(nint menu)
    {
        Win32.DestroyMenu(menu);
        _paths.Clear();
        _commands.Clear();
    }

    // The menu at path: the icon's own filled at once, one inside it as it opens, when the app reads it out.
    internal nint NewMenu(int[] path)
    {
        nint menu = Win32.CreatePopupMenu();
        _paths[menu] = path;
        if (path.Length == 0)
        {
            Fill(menu, path);
        }

        return menu;
    }

    private void Fill(nint menu, int[] path)
    {
        IReadOnlyList<SystemMenuItem> items = _menu.Items(path);
        for (int index = 0; index < items.Count; index++)
        {
            SystemMenuItem item = items[index];
            if (item.AfterSeparator)
            {
                Win32.AppendMenuW(menu, MenuSeparator, 0, null);
            }

            uint flags = (item.Enabled ? 0 : MenuGrayed) | (item.Checked ? MenuChecked : 0);
            nint does;
            if (item.HasMenu)
            {
                flags |= MenuPopup;
                does = NewMenu([.. path, index]);
            }
            else
            {
                _commands.Add((path, index, item.Name));
                does = _commands.Count;
            }

            fixed (char* text = Label(item))
            {
                Win32.AppendMenuW(menu, flags, does, text);
            }

            if (item is { Kind: SystemMenuKind.Radio, Checked: true, HasMenu: false })
            {
                Win32.CheckMenuRadioItem(menu, (uint)does, (uint)does, (uint)does, 0); // a dot in place of the tick
            }
        }
    }

    // An ampersand would underline the letter after it, and a tab starts the shortcut's column.
    internal static string Label(SystemMenuItem item)
    {
        string name = item.Name.Replace("&", "&&").Replace('\t', ' ');
        return item.Shortcut.IsNone ? name : $"{name}\t{item.Shortcut}";
    }
}
