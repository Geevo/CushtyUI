using System.Diagnostics.CodeAnalysis;
using GpuCs.Platform;
using GpuCs.Platform.Sdl3;
using GpuCs.Platform.Win32;

namespace GpuCs.Hosting;

/// <summary>
/// Which window system the desktop's windows are made with: SDL, or on Windows gpu-cs's own on user32
/// (<see cref="Win32Window"/>). <c>GPUCS_PLATFORM=win32</c> or <c>sdl</c> picks at startup; an app published with
/// <c>-p:GpuCsPlatform=win32</c> (or <c>sdl</c>) has it fixed and the other left out of the executable.
/// </summary>
internal static class DesktopPlatform
{
    private const string Switch = "GpuCs.Platform.Win32";

    /// <summary>Whether the windows are gpu-cs's own on user32.</summary>
    [System.Runtime.Versioning.SupportedOSPlatformGuard("windows")]
    public static bool UsesWin32 => OperatingSystem.IsWindows() && Win32Chosen;

    [FeatureSwitchDefinition(Switch)]
    private static bool Win32Chosen => AppContext.TryGetSwitch(Switch, out bool on) ? on : Win32Asked;

    // Read once: the loop asks each time it waits.
    private static readonly bool Win32Asked =
        Environment.GetEnvironmentVariable("GPUCS_PLATFORM") is "win32" or "windows";

    /// <summary>Opens a window, hidden (<see cref="IPlatformWindow.Show"/>).</summary>
    public static IPlatformWindow Open(
        string title, WindowBounds placement, bool resizable, WindowFrame frame, bool maximized)
    {
        if (UsesWin32)
        {
            return new Win32Window(title, placement, resizable, frame, maximized);
        }

        return new Sdl3Window(title, placement, resizable, frame, maximized);
    }

    /// <summary>
    /// Blocks until at least one event of any window arrives, or the timeout elapses (negative: no timeout).
    /// </summary>
    public static bool WaitAny(out PlatformEvent platformEvent, int timeoutMs) => UsesWin32
        ? Win32Window.WaitAny(out platformEvent, timeoutMs)
        : Sdl3Window.WaitAny(out platformEvent, timeoutMs);

    /// <summary>The next pending event of any window, if there is one.</summary>
    public static bool PollAny(out PlatformEvent platformEvent) => UsesWin32
        ? Win32Window.PollAny(out platformEvent)
        : Sdl3Window.PollAny(out platformEvent);

    /// <summary>
    /// Windows, from inside <see cref="WindowHooks.ModalSizing"/>: moves the window to the size it was called with now.
    /// </summary>
    public static void MoveToSizing(uint id)
    {
        if (UsesWin32)
        {
            Win32Window.MoveToSizing(id);
        }
        else
        {
            Sdl3Window.MoveToSizing(id);
        }
    }

    /// <summary>
    /// The app's identifier for the desktop (Wayland's app_id, X11's WM_CLASS), set before the first window.
    /// </summary>
    public static void SetAppId(string appId)
    {
        if (UsesWin32)
        {
            Win32Window.AppId = appId;
        }
        else
        {
            Sdl3Window.AppId = appId;
        }
    }

    /// <summary>The OS's light or dark preference.</summary>
    public static UI.SystemTheme SystemTheme => UsesWin32 ? Win32Window.SystemTheme : Sdl3Window.SystemTheme;

    /// <summary>Opens a web or mail link with the desktop's app for it.</summary>
    public static Func<string, bool> UrlOpener => UsesWin32 ? Win32Urls.Open : SdlUrls.Open;

    /// <summary>What makes the windows, for the start line: "SDL 3.4.0 (windows, Win32)" or "Win32 (Win32)".</summary>
    public static string Describe(IPlatformWindow window, NativeSurfaceKind surface)
    {
        if (UsesWin32)
        {
            return $"gpu-cs Win32 ({surface})";
        }

        // SDL packs its version as major * 1000000 + minor * 1000 + micro.
        int version = Sdl3Window.SdlVersion;
        return $"SDL {version / 1000000}.{version / 1000 % 1000}.{version % 1000} ({window.VideoDriver}, {surface})";
    }
}
