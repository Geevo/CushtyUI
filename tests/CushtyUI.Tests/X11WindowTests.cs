using CushtyUI.Hosting;
using CushtyUI.Platform;
using CushtyUI.Platform.Linux;
using CushtyUI.Platform.X11;
using static CushtyUI.Hosting.DesktopPlatform;

namespace CushtyUI.Tests;

// CushtyUI's own windows on X11 (CUSHTY_PLATFORM=x11). What needs a server was tried under XWayland on KDE Plasma by
// hand; these are the parts that don't: which window gets a shadow's margin, the scale from Xft.dpi, the properties
// the window manager reads, and which window system a Linux app opens with.
public class X11WindowTests
{
    [Test]
    public async Task WithoutACompositorAWindowOfItsOwnFrameHasNoMarginAndSoSquareCorners()
    {
        await Assert.That(X11Window.HasShadowMargin(WindowFrame.Custom, true, compositing: true)).IsTrue();
        await Assert.That(X11Window.HasShadowMargin(WindowFrame.Custom, true, compositing: false)).IsFalse();
        await Assert.That(X11Window.HasShadowMargin(WindowFrame.Custom, alphaVisual: false, true)).IsFalse();
        await Assert.That(X11Window.HasShadowMargin(WindowFrame.System, true, true)).IsFalse();
    }

    // _MOTIF_WM_HINTS: flags (1 functions given, 2 decorations given), functions (2 resize, 4 move, 8 minimise,
    // 16 maximise, 32 close), decorations (none). A window with every button and the system's frame sets none.
    private static string Hints(bool systemFrame, bool minimize, bool maximize) =>
        string.Join(',', X11Window.MotifHints(systemFrame, minimize, maximize));

    [Test]
    public async Task AButtonLeftOutIsAFunctionTheWindowManagerIsNotGiven()
    {
        await Assert.That(Hints(true, true, true)).IsEqualTo("0,0,0,0,0");
        await Assert.That(Hints(false, true, true)).IsEqualTo("2,0,0,0,0");
        await Assert.That(Hints(true, false, true)).IsEqualTo("1,54,0,0,0");
        await Assert.That(Hints(false, true, false)).IsEqualTo("3,46,0,0,0");
    }

    [Test]
    [Arguments("Xft.dpi:\t120\nXft.antialias:\t1\n", 1.25f)]
    [Arguments("Xcursor.size:\t24\nXft.dpi: 144", 1.5f)]
    [Arguments("Xft.dpi:\t96", 1f)]
    [Arguments("Xcursor.size:\t24", 1f)]
    [Arguments("Xft.dpi:\tnone", 1f)]
    [Arguments("", 1f)]
    public async Task TheScaleIsXftDpiOverNinetySix(string resources, float scale)
    {
        await Assert.That(X11Connection.ScaleFromResources(resources)).IsEqualTo(scale);
    }

    [Test]
    public async Task AnIconIsItsSizeThenStraightAlphaArgbPixels()
    {
        byte[] rgba = [255, 0, 0, 128, 1, 2, 3, 255];
        uint[] data = X11Window.IconData(2, 1, rgba);
        await Assert.That(string.Join(",", data.Select(value => value.ToString("x8")))).IsEqualTo(
            "00000002,00000001,80ff0000,ff010203");
    }

    [Test]
    public async Task AFixedSizeIsTheLeastAndTheMostAndAGivenPositionIsTheUsers()
    {
        uint[] hints = X11Window.SizeHints(positionGiven: true, 300, 200, 300, 200);
        const uint UserPosition = 1, ProgramPosition = 4, MinSize = 16, MaxSize = 32, WindowGravity = 512;
        await Assert.That(hints.Length).IsEqualTo(18);
        await Assert.That(hints[0]).IsEqualTo(UserPosition | ProgramPosition | MinSize | MaxSize | WindowGravity);
        await Assert.That(string.Join(",", hints[5..9])).IsEqualTo("300,200,300,200");
        const uint StaticGravity = 10; // the position is the window's, not its title bar's
        await Assert.That(hints[17]).IsEqualTo(StaticGravity);
        await Assert.That(X11Window.SizeHints(false, 0, 0, 0, 0)[0]).IsEqualTo(WindowGravity);
    }

    [Test]
    public async Task ACursorHasItsThemeNameAndTheOlderOne()
    {
        await Assert.That(LinuxCursors.Names(PointerCursor.Text).Name).IsEqualTo("text");
        await Assert.That(LinuxCursors.Names(PointerCursor.ResizeDiagonalDown).Legacy)
            .IsEqualTo("bottom_right_corner");
        await Assert.That(LinuxCursors.Names(PointerCursor.Default).Legacy).IsEqualTo("left_ptr");
    }

    [Test]
    public async Task ModifiersComeFromTheEventsState()
    {
        await Assert.That(X11Connection.ModifiersOf(1 | 4)).IsEqualTo(KeyModifiers.Shift | KeyModifiers.Ctrl);
        await Assert.That(X11Connection.ModifiersOf(8 | 0x40)).IsEqualTo(KeyModifiers.Alt | KeyModifiers.Meta);
        await Assert.That(X11Connection.ModifiersOf(2 | 0x10)).IsEqualTo(KeyModifiers.None); // Caps and Num Lock
    }

    [Test]
    [Arguments(null, true, true)]
    [Arguments("", true, true)]
    [Arguments("linux", true, true)]
    [Arguments("wayland", true, false)]
    [Arguments("x11", false, true)]
    [Arguments("sdl", false, false)]
    [Arguments("win32", false, false)]
    public async Task NothingAskedForIsOurOwnWindowsOnLinuxAndSdlIsAskedFor(string? asked, bool wayland, bool x11)
    {
        await Assert.That(OwnOnLinux(asked, ownOnly: false)).IsEqualTo((wayland, x11));
    }

    // CUSHTY_PLATFORM=sdl opened SDL's window, or none, in an app with no SDL in it.
    [Test]
    [Arguments(null, true, true)]
    [Arguments("sdl", true, true)]
    [Arguments("wayland", true, false)]
    [Arguments("x11", false, true)]
    public async Task AnAppHasNoSdlToAskFor(string? asked, bool wayland, bool x11)
    {
        await Assert.That(OwnOnLinux(asked, ownOnly: true)).IsEqualTo((wayland, x11));
        LinuxWindows opened = PickLinux(wayland, x11, ownOnly: true, waylandSession: true, () => false, () => false);
        await Assert.That(opened).IsNotEqualTo(LinuxWindows.Sdl);
    }

    [Test]
    public async Task InTheTestsBuildSdlOpensWhereNeitherServerAnswers()
    {
        static bool Yes() => true;
        static bool No() => false;
        (bool wayland, bool x11) = OwnOnLinux(null, ownOnly: false);
        await Assert.That(PickLinux(wayland, x11, false, true, Yes, Yes)).IsEqualTo(LinuxWindows.Wayland);
        await Assert.That(PickLinux(wayland, x11, false, waylandSession: false, Yes, Yes)).IsEqualTo(LinuxWindows.X11);
        await Assert.That(PickLinux(wayland, x11, false, waylandSession: true, No, Yes)).IsEqualTo(LinuxWindows.X11);
        await Assert.That(PickLinux(wayland, x11, false, waylandSession: true, No, No)).IsEqualTo(LinuxWindows.Sdl);
        await Assert.That(PickLinux(wayland, x11, false, waylandSession: false, Yes, No)).IsEqualTo(LinuxWindows.Sdl);
    }

    [Test]
    public async Task LinuxOpensWaylandInAWaylandSessionElseX11()
    {
        static bool Yes() => true;
        static bool No() => false;
        await Assert.That(PickLinux(true, true, true, waylandSession: true, Yes, Yes)).IsEqualTo(LinuxWindows.Wayland);
        await Assert.That(PickLinux(true, true, true, waylandSession: false, Yes, Yes)).IsEqualTo(LinuxWindows.X11);
        await Assert.That(PickLinux(true, true, false, waylandSession: true, No, Yes)).IsEqualTo(LinuxWindows.X11);
    }

    [Test]
    public async Task OneAskedForIsTakenWhereItsServerAnswersOrNoSdlIsThere()
    {
        static bool Yes() => true;
        static bool No() => false;
        await Assert.That(PickLinux(false, true, false, true, Yes, Yes)).IsEqualTo(LinuxWindows.X11);
        await Assert.That(PickLinux(false, true, false, true, Yes, No)).IsEqualTo(LinuxWindows.Sdl);
        await Assert.That(PickLinux(false, true, ownOnly: true, true, No, No)).IsEqualTo(LinuxWindows.X11);
        await Assert.That(PickLinux(true, false, false, false, Yes, Yes)).IsEqualTo(LinuxWindows.Wayland);
        await Assert.That(PickLinux(false, false, false, true, Yes, Yes)).IsEqualTo(LinuxWindows.Sdl);
    }
}
