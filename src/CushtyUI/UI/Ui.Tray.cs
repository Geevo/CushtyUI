using System.Runtime.CompilerServices;
using CushtyUI.Imaging;

namespace CushtyUI;

// An icon in the system's tray, described on the page as anything else is.
public sealed partial class Ui<TMsg>
{
    /// <summary>What the tree does for the page's tray icons, made by the first; null in an app with none.</summary>
    internal TrayWork<TMsg>? TrayWork { get; private set; }

    /// <summary>
    /// Whether this desktop has a tray for a <c>TrayIcon</c> to show in: true on Windows and macOS, on Linux where the
    /// desktop shows such icons (KDE and most others do, GNOME only with an extension), false on a phone and in a
    /// browser. Ask before hiding a window whose way back is the icon; the window renders again when it changes.
    /// </summary>
    public bool HasTray => !Offscreen && CommandScope.Context is { Windows: { } windows } && windows.HasTray;

    /// <summary>
    /// An icon in the system's tray (a Mac's menu bar) for as long as it is described, the window hidden or not:
    /// <paramref name="icon"/> in one colour, which the tray picks to suit it, <paramref name="name"/> for the pointer
    /// over it and for screen readers, and <paramref name="click"/> for what a click does. Its menu is what's in its
    /// <c>using</c>, <c>MenuItem</c>, <c>MenuCheck</c>, <c>MenuHeading</c>, <c>MenuSeparator</c> and <c>SubMenu</c>,
    /// drawn by the system: a right click opens it, and a click too where there is no <paramref name="click"/>. It
    /// takes no room on the page. See <c>HasTray</c> for where there is one.
    /// </summary>
    private Element<TMsg> TrayIconCore(
        VectorPath icon, ReadOnlySpan<char> name, TMsg? click = null, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        ArgumentNullException.ThrowIfNull(icon);
        Element<TMsg> element = MakeTrayIcon(name, click);
        Pictures.Of(ref Items[element.Index].Picture, ref Items[element.Index].Parts).IconPath = icon.ForTheme(Theme);
        return element;
    }

    /// <summary>
    /// As the other <c>TrayIcon</c>, with an icon in colours of its own: a picture of the app's, square and at least
    /// 64 pixels a side to be sharp on every screen.
    /// </summary>
    private Element<TMsg> TrayIconCore(
        ImageSource icon, ReadOnlySpan<char> name, TMsg? click = null, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        ArgumentNullException.ThrowIfNull(icon);
        Element<TMsg> element = MakeTrayIcon(name, click);
        Pictures.Of(ref Items[element.Index].Picture, ref Items[element.Index].Parts).Image = icon;
        return element;
    }

    // Its icon and items are elements like any others, so the page's data, a script and a test reach them, but none
    // of it is in the window: no room, no input and no focus there.
    private Element<TMsg> MakeTrayIcon(ReadOnlySpan<char> name, TMsg? click)
    {
        TrayWork ??= ElementTree<TMsg>.MakeTrayWork();
        Element<TMsg> element = BoxCore().Role(Role.TrayIcon).Absolute(0, 0).Size(0, 0).Clip().Inert()
            .Control<TrayMenuState>();
        if (!name.IsEmpty)
        {
            element.Label(name);
        }

        if (click is { } message)
        {
            element.OnClick(message);
        }

        // Where nothing shows such icons it is only inert: a screen reader isn't told of a menu nobody can open.
        Items[element.Index].Tray = CommandScope.Context is not { Windows: null };
        return element;
    }
}
