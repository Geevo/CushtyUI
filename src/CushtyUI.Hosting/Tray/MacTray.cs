using System.Runtime.Versioning;
using CushtyUI.Platform.Cocoa;

namespace CushtyUI.Hosting.Tray;

/// <summary>The right of the Mac's menu bar: an icon there from <see cref="CocoaTrayIcon"/>.</summary>
[SupportedOSPlatform("macos")]
internal sealed class MacTray(Action wake) : SystemTray(wake)
{
    public override bool HasTray => true;

    protected override void Put(TrayEntry entry)
    {
        var icon = (CocoaTrayIcon)(entry.Shown ??= new CocoaTrayIcon(entry, entry.Click));
        icon.Show(entry.Look);
    }
}
