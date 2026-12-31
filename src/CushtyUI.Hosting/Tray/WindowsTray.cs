using System.Runtime.Versioning;
using CushtyUI.Platform.Win32;

namespace CushtyUI.Hosting.Tray;

/// <summary>
/// The taskbar's notification area, which every Windows desktop has: an icon there from <see cref="Win32TrayIcon"/>.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsTray(Action wake) : SystemTray(wake)
{
    public override bool HasTray => true;

    protected override void Put(TrayEntry entry)
    {
        var icon = (Win32TrayIcon)(entry.Shown ??= new Win32TrayIcon(entry, entry.Click));
        icon.Show(entry.Look);
    }
}
