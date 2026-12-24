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
}
