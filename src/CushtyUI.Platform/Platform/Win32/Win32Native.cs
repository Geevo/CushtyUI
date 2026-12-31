using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace CushtyUI.Platform.Win32;

// The parts of user32, kernel32, imm32, shell32, dwmapi and advapi32 the window calls, as winuser.h and the others lay
// them out. Every signature is blittable, so LibraryImport makes no marshalling stubs: NativeAOT-safe.

// WINDOWCOMPOSITIONATTRIBDATA: user32's undocumented per-window attribute, here the dark colours of its menus.
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct CompositionAttribute
{
    public int Attribute;
    public void* Data;
    public nuint Size;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativePoint
{
    public int X, Y;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeRect
{
    public int Left, Top, Right, Bottom;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeMessage
{
    public nint Window;
    public uint Message;
    public nint WParam;
    public nint LParam;
    public uint Time;
    public NativePoint Point;
    public uint Private;
}

[StructLayout(LayoutKind.Sequential)]
internal struct WindowClass
{
    public uint Size;
    public uint Style;
    public nint Procedure;
    public int ClassExtra;
    public int WindowExtra;
    public nint Instance;
    public nint Icon;
    public nint Cursor;
    public nint Background;
    public nint MenuName;
    public nint ClassName;
    public nint SmallIcon;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MinMaxInfo
{
    public NativePoint Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
}

[InlineArray(32)]
internal struct DeviceName
{
    private char _first;
}

[InlineArray(128)]
internal struct DeviceString
{
    private char _first;
}

/// <summary>WINDOWPLACEMENT: where a window goes back to when restored, and how it is shown.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct WindowPlacement
{
    public uint Length;
    public uint Flags;
    public uint ShowCommand;
    public NativePoint MinPosition, MaxPosition;
    public NativeRect NormalPosition;
}

/// <summary>FLASHWINFO.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct FlashInfo
{
    public uint Size;
    public nint Window;
    public uint Flags;
    public uint Count;
    public uint Timeout;
}

/// <summary>MONITORINFOEXW.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct MonitorInfo
{
    public uint Size;
    public NativeRect Monitor, Work;
    public uint Flags;
    public DeviceName Device;
}

/// <summary>DISPLAY_DEVICEW.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct DisplayDevice
{
    public uint Size;
    public DeviceName Name;
    public DeviceString Description;
    public uint StateFlags;
    public DeviceString Id;
    public DeviceString Key;
}

/// <summary>DEVMODEW, only the fields read: its size and the refresh rate.</summary>
[StructLayout(LayoutKind.Explicit, Size = 220)]
internal struct DisplayMode
{
    [FieldOffset(68)] public ushort Size;
    [FieldOffset(184)] public uint Frequency;
}

/// <summary>TOUCHINPUT.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct TouchInput
{
    public int X, Y; // hundredths of a physical screen pixel
    public nint Source;
    public uint Id;
    public uint Flags;
    public uint Mask;
    public uint Time;
    public nuint ExtraInfo;
    public uint ContactWidth, ContactHeight;
}

/// <summary>COMPOSITIONFORM.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct CompositionForm
{
    public uint Style;
    public NativePoint Current;
    public NativeRect Area;
}

/// <summary>CANDIDATEFORM.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct CandidateForm
{
    public uint Index;
    public uint Style;
    public NativePoint Current;
    public NativeRect Area;
}

/// <summary>TRACKMOUSEEVENT.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct TrackMouse
{
    public uint Size, Flags;
    public nint Window;
    public uint HoverTime;
}

// NOTIFYICONDATAW: an icon in the taskbar's notification area.
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct NotifyIcon
{
    public const int TipLength = 128;
    public uint Size;
    public nint Window;
    public uint Id;
    public uint Flags;
    public uint CallbackMessage;
    public nint Icon;
    public fixed char Tip[TipLength];
    public uint State;
    public uint StateMask;
    public fixed char Info[256];
    public uint Version;
    public fixed char InfoTitle[64];
    public uint InfoFlags;
    public Guid Item;
    public nint BalloonIcon;
}

internal static unsafe partial class Win32
{
    private const string User = "user32.dll";

    [LibraryImport("kernel32.dll")]
    public static partial nint GetModuleHandleW(char* name);

    [LibraryImport("kernel32.dll")]
    public static partial uint GetTickCount();

    [LibraryImport("wtsapi32.dll")]
    public static partial int WTSRegisterSessionNotification(nint hwnd, uint flags);

    [LibraryImport("wtsapi32.dll")]
    public static partial int WTSUnRegisterSessionNotification(nint hwnd);

    [LibraryImport("winmm.dll")]
    public static partial uint timeBeginPeriod(uint milliseconds);

    [LibraryImport("kernel32.dll")]
    public static partial nint CreateWaitableTimerExW(nint attributes, char* name, uint flags, uint access);

    [LibraryImport("kernel32.dll")]
    public static partial uint WaitForSingleObject(SafeHandle handle, uint milliseconds);

    [LibraryImport("kernel32.dll")]
    public static partial int SetWaitableTimer(
        nint timer, long* due, int period, nint completion, nint argument, int resume);

    [LibraryImport(User)]
    public static partial ushort RegisterClassExW(WindowClass* windowClass);

    [LibraryImport(User)]
    public static partial nint CreateWindowExW(
        uint extendedStyle, nint className, char* title, uint style, int x, int y, int width, int height,
        nint parent, nint menu, nint instance, nint parameter);

    [LibraryImport(User)]
    public static partial int DestroyWindow(nint window);

    [LibraryImport(User)]
    public static partial nint DefWindowProcW(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport(User)]
    public static partial int PeekMessageW(NativeMessage* message, nint window, uint first, uint last, uint remove);

    [LibraryImport(User)]
    public static partial int TranslateMessage(NativeMessage* message);

    [LibraryImport(User)]
    public static partial nint DispatchMessageW(NativeMessage* message);

    [LibraryImport(User)]
    public static partial uint MsgWaitForMultipleObjectsEx(
        uint count, nint* handles, uint milliseconds, uint wakeMask, uint flags);

    [LibraryImport(User)]
    public static partial int PostMessageW(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport(User)]
    public static partial nint SendMessageW(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport(User)]
    public static partial int GetMessageTime();

    [LibraryImport(User)]
    public static partial nuint GetMessageExtraInfo();

    [LibraryImport(User)]
    public static partial int ShowWindow(nint window, int command);

    [LibraryImport(User)]
    public static partial int SetWindowTextW(nint window, char* text);

    [LibraryImport(User)]
    public static partial int SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [LibraryImport(User)]
    public static partial int GetClientRect(nint window, NativeRect* rect);

    [LibraryImport(User)]
    public static partial int GetWindowRect(nint window, NativeRect* rect);

    [LibraryImport(User)]
    public static partial int ClientToScreen(nint window, NativePoint* point);

    [LibraryImport(User)]
    public static partial int ScreenToClient(nint window, NativePoint* point);

    [LibraryImport(User)]
    public static partial int AdjustWindowRectExForDpi(NativeRect* rect, uint style, int menu, uint extended, uint dpi);

    [LibraryImport(User)]
    public static partial uint GetDpiForWindow(nint window);

    [LibraryImport(User)]
    public static partial int SetProcessDpiAwarenessContext(nint context);

    [LibraryImport(User)]
    public static partial int IsZoomed(nint window);

    [LibraryImport(User)]
    public static partial int IsIconic(nint window);

    [LibraryImport(User)]
    public static partial int SetForegroundWindow(nint window);

    [LibraryImport(User)]
    public static partial int BringWindowToTop(nint window);

    [LibraryImport(User)]
    public static partial int EnableWindow(nint window, int enable);

    [LibraryImport(User)]
    public static partial nint SetWindowLongPtrW(nint window, int index, nint value);

    [LibraryImport(User)]
    public static partial nint GetWindowLongPtrW(nint window, int index);

    [LibraryImport(User)]
    public static partial int GetWindowPlacement(nint window, WindowPlacement* placement);

    [LibraryImport(User)]
    public static partial int SetWindowPlacement(nint window, WindowPlacement* placement);

    [LibraryImport(User)]
    public static partial int FlashWindowEx(FlashInfo* info);

    [LibraryImport(User)]
    public static partial int GetCursorPos(NativePoint* point);

    [LibraryImport(User)]
    public static partial nint WindowFromPoint(NativePoint point);

    [LibraryImport(User)]
    public static partial nint SetCapture(nint window);

    [LibraryImport(User)]
    public static partial nint SetFocus(nint window);

    [LibraryImport(User)]
    public static partial nint GetFocus();

    [LibraryImport(User)]
    public static partial int IsChild(nint parent, nint window);

    [LibraryImport(User)]
    public static partial int ReleaseCapture();

    [LibraryImport(User)]
    public static partial int TrackMouseEvent(TrackMouse* track);

    [LibraryImport(User)]
    public static partial short GetKeyState(int virtualKey);

    [LibraryImport(User)]
    public static partial uint MapVirtualKeyW(uint code, uint mapType);

    [LibraryImport(User)]
    public static partial uint GetDoubleClickTime();

    [LibraryImport(User)]
    public static partial int GetSystemMetrics(int index);

    [LibraryImport(User)]
    public static partial nint LoadCursorW(nint instance, nint name);

    [LibraryImport(User)]
    public static partial nint SetCursor(nint cursor);

    [LibraryImport(User)]
    public static partial int ValidateRect(nint window, NativeRect* rect);

    [LibraryImport(User)]
    public static partial nint MonitorFromWindow(nint window, uint flags);

    [LibraryImport(User)]
    public static partial int GetMonitorInfoW(nint monitor, MonitorInfo* info);

    [LibraryImport("user32.dll")]
    public static partial nint MonitorFromPoint(NativePoint point, uint flags);

    [LibraryImport(User)]
    public static partial int EnumDisplayDevicesW(char* device, uint index, DisplayDevice* info, uint flags);

    [LibraryImport(User)]
    public static partial int EnumDisplaySettingsW(char* device, int mode, DisplayMode* settings);

    [LibraryImport(User)]
    public static partial int RegisterTouchWindow(nint window, uint flags);

    [LibraryImport(User)]
    public static partial int GetTouchInputInfo(nint touch, uint count, TouchInput* inputs, int size);

    [LibraryImport(User)]
    public static partial int CloseTouchInputHandle(nint touch);

    [LibraryImport(User)]
    public static partial nint CreateIconFromResourceEx(
        byte* bits, uint size, int icon, uint version, int width, int height, uint flags);

    [LibraryImport(User)]
    public static partial int DestroyIcon(nint icon);

    [LibraryImport(User)]
    public static partial int OpenClipboard(nint owner);

    [LibraryImport(User)]
    public static partial int CloseClipboard();

    [LibraryImport(User)]
    public static partial int EmptyClipboard();

    [LibraryImport(User)]
    public static partial nint SetClipboardData(uint format, nint memory);

    [LibraryImport(User)]
    public static partial nint GetClipboardData(uint format);

    [LibraryImport(User)]
    public static partial int IsClipboardFormatAvailable(uint format);

    [LibraryImport(User)]
    public static partial uint RegisterClipboardFormatW(char* name);

    [LibraryImport("kernel32.dll")]
    public static partial nint GlobalAlloc(uint flags, nuint bytes);

    [LibraryImport("kernel32.dll")]
    public static partial nint GlobalFree(nint memory);

    [LibraryImport("kernel32.dll")]
    public static partial void* GlobalLock(nint memory);

    [LibraryImport("kernel32.dll")]
    public static partial int GlobalUnlock(nint memory);

    [LibraryImport("kernel32.dll")]
    public static partial nuint GlobalSize(nint memory);

    [LibraryImport("imm32.dll")]
    public static partial nint ImmGetContext(nint window);

    [LibraryImport("imm32.dll")]
    public static partial int ImmReleaseContext(nint window, nint context);

    [LibraryImport("imm32.dll")]
    public static partial int ImmGetCompositionStringW(nint context, uint index, void* buffer, uint bytes);

    [LibraryImport("imm32.dll")]
    public static partial int ImmSetCompositionWindow(nint context, CompositionForm* form);

    [LibraryImport("imm32.dll")]
    public static partial int ImmSetCandidateWindow(nint context, CandidateForm* form);

    [LibraryImport("imm32.dll")]
    public static partial int ImmAssociateContextEx(nint window, nint context, uint flags);

    [LibraryImport("imm32.dll")]
    public static partial int ImmNotifyIME(nint context, uint action, uint index, uint value);

    [LibraryImport("shell32.dll")]
    public static partial nint ShellExecuteW(
        nint window, char* operation, char* file, char* parameters, char* directory, int show);

    [LibraryImport("kernel32.dll")]
    public static partial nint GetProcAddress(nint module, nint ordinal);

    [LibraryImport("user32.dll")]
    public static partial int SetWindowCompositionAttribute(nint window, CompositionAttribute* data);

    [LibraryImport("dwmapi.dll")]
    public static partial int DwmSetWindowAttribute(nint window, uint attribute, void* value, uint size);

    [LibraryImport("advapi32.dll")]
    public static partial int RegGetValueW(
        nint key, char* subKey, char* valueName, uint flags, uint* type, void* data, uint* dataSize);

    [LibraryImport("shell32.dll")]
    public static partial int Shell_NotifyIconW(uint message, NotifyIcon* data);

    [LibraryImport(User)]
    public static partial uint RegisterWindowMessageW(char* name);

    [LibraryImport(User)]
    public static partial nint FindWindowW(char* className, char* title);

    [LibraryImport(User)]
    public static partial int GetSystemMetricsForDpi(int index, uint dpi);

    [LibraryImport(User)]
    public static partial uint GetDpiForSystem();

    [LibraryImport(User)]
    public static partial nint CreatePopupMenu();

    [LibraryImport(User)]
    public static partial int DestroyMenu(nint menu);

    [LibraryImport(User)]
    public static partial int AppendMenuW(nint menu, uint flags, nint idOrMenu, char* text);

    [LibraryImport(User)]
    public static partial int CheckMenuRadioItem(nint menu, uint first, uint last, uint check, uint flags);

    [LibraryImport(User)]
    public static partial int GetMenuItemCount(nint menu);

    [LibraryImport(User)]
    public static partial int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint window, nint area);

    [LibraryImport(User)]
    public static partial int EndMenu();

    [LibraryImport(User)]
    public static partial nint SetTimer(nint window, nint id, uint milliseconds, nint procedure);

    [LibraryImport(User)]
    public static partial int KillTimer(nint window, nint id);
}
