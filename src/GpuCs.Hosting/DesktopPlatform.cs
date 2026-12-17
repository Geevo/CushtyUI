using System.Diagnostics.CodeAnalysis;
using GpuCs.Platform;
using GpuCs.Platform.AtSpi;
using GpuCs.Platform.Portal;
using GpuCs.Platform.Sdl3;
using GpuCs.Platform.Wayland;
using GpuCs.Platform.Win32;

namespace GpuCs.Hosting;

/// <summary>
/// Which window system the desktop's windows are made with: SDL, or gpu-cs's own on user32 (<see cref="Win32Window"/>)
/// or Wayland (<see cref="WaylandWindow"/>). <c>GPUCS_PLATFORM=win32</c>, <c>wayland</c> or <c>sdl</c> picks at
/// startup; an app published with <c>-p:GpuCsPlatform=win32</c> (or <c>wayland</c>, <c>sdl</c>) has it fixed and the
/// others left out of the executable. Wayland's falls back to SDL where no compositor answers.
/// </summary>
internal static class DesktopPlatform
{
    private const string Switch = "GpuCs.Platform.Win32";
    private const string WaylandSwitch = "GpuCs.Platform.Wayland";
    private const string WaylandOnlySwitch = "GpuCs.Platform.WaylandOnly";

    /// <summary>Whether the windows are gpu-cs's own on user32.</summary>
    [System.Runtime.Versioning.SupportedOSPlatformGuard("windows")]
    public static bool UsesWin32 => OperatingSystem.IsWindows() && Win32Chosen;

    [FeatureSwitchDefinition(Switch)]
    private static bool Win32Chosen => AppContext.TryGetSwitch(Switch, out bool on) ? on : Win32Asked;

    // Read once: the loop asks each time it waits.
    private static readonly bool Win32Asked =
        Environment.GetEnvironmentVariable("GPUCS_PLATFORM") is "win32" or "windows";

    /// <summary>Whether the windows are gpu-cs's own on Wayland (asked for, and a compositor answered).</summary>
    [System.Runtime.Versioning.SupportedOSPlatformGuard("linux")]
    public static bool UsesWayland => OperatingSystem.IsLinux() && WaylandChosen && (WaylandOnly || WaylandAnswered);

    // Published with GpuCsPlatform=wayland: no SDL to fall back to.
    /// <summary>SDL is in the app: it can open SDL's window (not when published with only gpu-cs's own).</summary>
    public static bool SdlLinked => !WaylandOnly && !(OperatingSystem.IsWindows() && Win32Chosen);

    [FeatureSwitchDefinition(WaylandOnlySwitch)]
    private static bool WaylandOnly => AppContext.TryGetSwitch(WaylandOnlySwitch, out bool on) && on;

    [FeatureSwitchDefinition(WaylandSwitch)]
    private static bool WaylandChosen => AppContext.TryGetSwitch(WaylandSwitch, out bool on) ? on : WaylandAsked;

    private static readonly bool WaylandAsked = Environment.GetEnvironmentVariable("GPUCS_PLATFORM") == "wayland";

    private static bool WaylandAnswered => s_waylandAnswered ??= WaylandWindow.Available;

    private static bool? s_waylandAnswered;

    /// <summary>Opens a window, hidden (<see cref="IPlatformWindow.Show"/>).</summary>
    public static IPlatformWindow Open(
        string title, WindowBounds placement, bool resizable, WindowFrame frame, bool maximized)
    {
        if (UsesWin32)
        {
            return new Win32Window(title, placement, resizable, frame, maximized);
        }

        if (UsesWayland)
        {
            var wayland = new WaylandWindow(title, placement, resizable, frame, maximized);
            // The desktop's file dialog, from its portal, over this window where the compositor lets it be named.
            wayland.FileDialogs = new PortalFileDialogs(wayland.PortalParent);
            return wayland;
        }

        return new Sdl3Window(title, placement, resizable, frame, maximized);
    }

    /// <summary>
    /// Blocks until at least one event of any window arrives, or the timeout elapses (negative: no timeout).
    /// </summary>
    public static bool WaitAny(out PlatformEvent platformEvent, int timeoutMs)
    {
        if (UsesWin32)
        {
            return Win32Window.WaitAny(out platformEvent, timeoutMs);
        }

        return UsesWayland
            ? WaylandWindow.WaitAny(out platformEvent, timeoutMs)
            : Sdl3Window.WaitAny(out platformEvent, timeoutMs);
    }

    /// <summary>The next pending event of any window, if there is one.</summary>
    public static bool PollAny(out PlatformEvent platformEvent)
    {
        if (UsesWin32)
        {
            return Win32Window.PollAny(out platformEvent);
        }

        return UsesWayland ? WaylandWindow.PollAny(out platformEvent) : Sdl3Window.PollAny(out platformEvent);
    }

    /// <summary>
    /// Windows, from inside <see cref="WindowHooks.ModalSizing"/>: moves the window to the size it was called with now.
    /// </summary>
    public static void MoveToSizing(uint id)
    {
        if (UsesWin32)
        {
            Win32Window.MoveToSizing(id);
        }
        else if (!UsesWayland)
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
        else if (UsesWayland)
        {
            WaylandWindow.AppId = appId;
        }
        else
        {
            Sdl3Window.AppId = appId;
        }
    }

    /// <summary>The OS's light or dark preference.</summary>
    public static UI.SystemTheme SystemTheme
    {
        get
        {
            if (UsesWin32)
            {
                return Win32Window.SystemTheme;
            }

            return UsesWayland ? PortalTheme() : Sdl3Window.SystemTheme;
        }
    }

    // The portal's color-scheme: 1 prefers dark, 2 prefers light, 0 no preference.
    private static UI.SystemTheme PortalTheme() =>
        PortalSettings.Read("org.freedesktop.appearance", "color-scheme") switch
        {
            1u => UI.SystemTheme.Dark,
            2u => UI.SystemTheme.Light,
            _ => UI.SystemTheme.Unknown,
        };

    /// <summary>Opens a web or mail link with the desktop's app for it.</summary>
    public static Func<string, bool> UrlOpener
    {
        get
        {
            if (UsesWin32)
            {
                return Win32Urls.Open;
            }

            return UsesWayland ? OpenWithDesktop : SdlUrls.Open;
        }
    }

    // xdg-open, as SDL_OpenURL does on Linux.
    private static bool OpenWithDesktop(string url)
    {
        if (!Links.CanOpen(url))
        {
            return false;
        }

        try
        {
            var start = new System.Diagnostics.ProcessStartInfo("xdg-open") { UseShellExecute = false };
            start.ArgumentList.Add(url);
            using var process = System.Diagnostics.Process.Start(start);
            return process != null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    /// <summary>What makes the windows, for the start line: "SDL 3.4.0 (windows, Win32)" or "Win32 (Win32)".</summary>
    public static string Describe(IPlatformWindow window, NativeSurfaceKind surface)
    {
        if (UsesWin32)
        {
            return $"gpu-cs Win32 ({surface})";
        }

        if (UsesWayland)
        {
            return $"gpu-cs Wayland ({surface})";
        }

        // SDL packs its version as major * 1000000 + minor * 1000 + micro.
        int version = Sdl3Window.SdlVersion;
        return $"SDL {version / 1000000}.{version / 1000 % 1000}.{version % 1000} ({window.VideoDriver}, {surface})";
    }
}
