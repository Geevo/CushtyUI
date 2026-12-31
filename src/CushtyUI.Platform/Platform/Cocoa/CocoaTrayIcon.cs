using System.Runtime.InteropServices;

namespace CushtyUI.Platform.Cocoa;

/// <summary>
/// An icon at the right of the Mac's menu bar (an NSStatusItem). A click runs <c>click</c> where the icon has a
/// command, a right click or one with ⌃ opens its menu; with no command every click opens it. An icon in one colour is
/// a template, which the menu bar draws in the colour of its own. On the app's thread.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("macos")]
internal sealed unsafe class CocoaTrayIcon : IDisposable
{
    private const int Side = 18; // points: the menu bar's icons are this tall
    private const int PixelsPerPoint = 2; // drawn for the finest screen, and halved on another

    private static readonly Dictionary<nint, CocoaTrayIcon> ByButton = [];
    private static nint s_target;

    private readonly ISystemMenu _host;
    private readonly Action _click;
    private readonly nint _item, _button, _menu;
    private bool _clicks, _disposed;

    public CocoaTrayIcon(ISystemMenu menu, Action click)
    {
        const double SquareLength = -2; // NSSquareStatusItemLength
        const nint LeftUp = 1 << 2, RightUp = 1 << 4; // NSEventMask
        (_host, _click) = (menu, click);
        nint bar = Objc.Send(Objc.Class("NSStatusBar"), Objc.Sel("systemStatusBar"));
        _item = Objc.Retain(Objc.Send(bar, Objc.Sel("statusItemWithLength:"), SquareLength));
        _button = Objc.Send(_item, Objc.Sel("button"));
        _menu = Objc.Retain(CocoaMenus.NewMenu(menu));
        ByButton[_button] = this;
        Objc.Call(_button, Objc.Sel("setTarget:"), Target());
        Objc.Call(_button, Objc.Sel("setAction:"), Objc.Sel("clicked:"));
        Objc.Send(_button, Objc.Sel("sendActionOn:"), LeftUp | RightUp);
    }

    /// <summary>The button in the menu bar, and the menu it opens (tests).</summary>
    internal (nint Button, nint Menu) Native => (_button, _menu);

    /// <summary>Those in the menu bar now (tests).</summary>
    internal static IReadOnlyCollection<CocoaTrayIcon> Shown => ByButton.Values;

    /// <summary>Has the icon look and answer as <paramref name="look"/> says.</summary>
    public void Show(TrayLook look)
    {
        const int Pixels = Side * PixelsPerPoint;
        nint image = CocoaImages.FromRgba(Pixels, Pixels, look.Draw(Pixels, new ColorF(0, 0, 0)));
        if (image != 0)
        {
            Objc.Call(image, Objc.Sel("setSize:"), new NSSize(Side, Side));
            Objc.Call(image, Objc.Sel("setTemplate:"), look.IsOneColor ? 1 : 0);
            Objc.Call(_button, Objc.Sel("setImage:"), image);
        }

        nint name = Objc.String(look.Name);
        Objc.Call(_button, Objc.Sel("setToolTip:"), look.Name.Length > 0 ? name : 0);
        Objc.Call(_button, Objc.Sel("setAccessibilityLabel:"), name);
        _clicks = look.Clicks;
        // The item opens a menu of its own at every click, and never sends its action then.
        Objc.Call(_item, Objc.Sel("setMenu:"), _clicks ? 0 : _menu);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ByButton.Remove(_button);
        CocoaMenus.Forget(_host);
        nint pool = Objc.PoolPush();
        nint bar = Objc.Send(Objc.Class("NSStatusBar"), Objc.Sel("systemStatusBar"));
        Objc.Call(bar, Objc.Sel("removeStatusItem:"), _item);
        Objc.Call(_item, Sels.Release);
        Objc.Call(_menu, Sels.Release);
        Objc.PoolPop(pool);
    }

    private static nint Target()
    {
        if (s_target == 0)
        {
            nint type = Objc.NewClass("NSObject", "CushtyTrayTarget");
            Objc.AddMethod(type, "clicked:", (delegate* unmanaged<nint, nint, nint, void>)&Clicked, "v@:@");
            Objc.Register(type);
            s_target = Objc.Send(Objc.Send(type, Sels.Alloc), Sels.Init);
        }

        return s_target;
    }

    [UnmanagedCallersOnly]
    private static void Clicked(nint self, nint selector, nint button)
    {
        if (ByButton.TryGetValue(button, out CocoaTrayIcon? icon))
        {
            icon.OnClick();
        }
    }

    private void OnClick()
    {
        const nint RightUp = 4; // NSEventTypeRightMouseUp
        const nint Control = 1 << 18; // NSEventModifierFlagControl
        nint now = Objc.Send(CocoaApp.App, Objc.Sel("currentEvent"));
        bool asksForMenu = now != 0
            && (Objc.Send(now, Sels.Type) == RightUp || (Objc.Send(now, Sels.ModifierFlags) & Control) != 0);
        if (!asksForMenu)
        {
            _click();
            return;
        }

        // Given the menu for this one click, which returns once the menu has closed.
        Objc.Call(_item, Objc.Sel("setMenu:"), _menu);
        Objc.Call(_button, Objc.Sel("performClick:"), 0);
        if (!_disposed && _clicks)
        {
            Objc.Call(_item, Objc.Sel("setMenu:"), 0);
        }
    }
}
