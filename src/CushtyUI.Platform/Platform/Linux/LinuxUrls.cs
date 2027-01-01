using System.ComponentModel;
using System.Diagnostics;
using CushtyUI.Platform.Wayland;

namespace CushtyUI.Platform.Linux;

/// <summary>
/// Opens web and mail links with the desktop's browser or mail app, through xdg-open as SDL_OpenURL does. Anything
/// else is refused (<see cref="Links.CanOpen"/>): the desktop would run the program a file or share names.
/// </summary>
internal static class LinuxUrls
{
    public static bool Open(string url)
    {
        if (!Links.CanOpen(url))
        {
            return false;
        }

        try
        {
            using var process = Process.Start(StartOf(url, WaylandConnection.WindowInUse?.GetActivationToken()));
            return process != null;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// The program that opens the link. Under Wayland a browser comes to the front only with a token from the app that
    /// was clicked, which it reads from its environment; without one it may open behind, or only ask for attention.
    /// </summary>
    internal static ProcessStartInfo StartOf(string url, string? token)
    {
        var start = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
        start.ArgumentList.Add(url);
        if (token != null)
        {
            start.Environment[WaylandWindow.StartupToken] = token;
        }

        return start;
    }
}
