using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// Settings opened from a button or Ctrl+D, and buttons that focus the name field from code, at once or a second on.
internal sealed partial class FocusApp : ComponentApp
{
    private readonly TextEditor _name = new();
    private double _focusAt = double.PositiveInfinity;

    public bool Open { get; set; }

    public ElementTree<Command> AppTree => Tree;

    [Command]
    private void FocusName()
    {
        _focusAt = double.PositiveInfinity;
        Focus("name");
    }

    [Command]
    private void FocusNameLater() => _focusAt = Now + 1;

    [Command]
    private void OpenSettings() => Open = true;

    [Command]
    private void CloseSettings() => Open = false;

    protected override void Render()
    {
        Root.Pad(20).Gap(8).Fill(Colors.Background);
        Shortcut(Keys.D, KeyModifiers.Ctrl, OpenSettingsCommand);
        At(_focusAt, FocusNameCommand);
        Button("Focus the name", FocusNameCommand);
        Button("Focus the name later", FocusNameLaterCommand);
        Button("Settings", OpenSettingsCommand);
        TextField(_name, "Name", id: "name", label: "Name");
        if (Open)
        {
            using (Dialog(label: "Settings").OnDismiss(CloseSettingsCommand))
            {
                Button("Done", CloseSettingsCommand);
            }
        }
    }
}

// Focus the app moves, or a dialog moves as it opens and closes, shows its ring as Windows' focus cues do: after a key
// that moves the focus, not after a press, a shortcut or typing. Opening Settings with the mouse drew a ring on its
// close button, closing a dialog left one on the button that opened it, and F11 for focus mode ringed the page.
public class FocusVisibleTests
{
    private static HeadlessHost Open(FontLibrary fonts, FocusApp app)
    {
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 400, Fonts = fonts });
        host.Settle();
        return host;
    }

    [Test]
    public async Task FocusAskedForAfterAClickShowsNoRingAndAfterATabDoes()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FocusApp();
        using HeadlessHost host = Open(fonts, app);
        host.Click("Focus the name", Role.Button);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Name");
        await Assert.That(app.AppTree.FocusRingShown).IsFalse();

        host.Key(Keys.Tab, KeyModifiers.Shift); // back past Settings and Focus the name later to Focus the name
        host.Key(Keys.Tab, KeyModifiers.Shift);
        host.Key(Keys.Tab, KeyModifiers.Shift);
        await Assert.That(host.Focused?.Name).IsEqualTo("Focus the name");
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Name");
        await Assert.That(app.AppTree.FocusRingShown).IsTrue();
    }

    [Test]
    public async Task ADialogOpenedWithAClickFocusesItsFirstControlWithoutTheRing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FocusApp();
        using HeadlessHost host = Open(fonts, app);
        host.Click("Settings", Role.Button);
        host.Settle();
        await Assert.That(app.Open).IsTrue();
        await Assert.That(host.Focused?.Name).IsEqualTo("Done");
        await Assert.That(app.AppTree.FocusRingShown).IsFalse();

        // Closed with a click, the focus goes back to Settings, still without the ring.
        host.Click("Done", Role.Button);
        host.Settle();
        await Assert.That(app.Open).IsFalse();
        await Assert.That(host.Focused?.Name).IsEqualTo("Settings");
        await Assert.That(app.AppTree.FocusRingShown).IsFalse();
    }

    [Test]
    public async Task ADialogOpenedWithAShortcutShowsNoRingUntilTheFocusIsMovedByKey()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FocusApp();
        using HeadlessHost host = Open(fonts, app);
        host.Click("Settings", Role.Button); // the focus on Settings, without the ring
        host.Settle();
        host.Click("Done", Role.Button);
        host.Settle();
        await Assert.That(app.AppTree.FocusRingShown).IsFalse();

        host.Key(Keys.D, KeyModifiers.Ctrl);
        host.Settle();
        await Assert.That(app.Open).IsTrue();
        await Assert.That(host.Focused?.Name).IsEqualTo("Done");
        await Assert.That(app.AppTree.FocusRingShown).IsFalse();

        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(app.Open).IsFalse();
        await Assert.That(host.Focused?.Name).IsEqualTo("Settings");
        await Assert.That(app.AppTree.FocusRingShown).IsFalse();
    }

    [Test]
    public async Task ADialogOpenedWithAShortcutAfterATabShowsTheRingAndSoDoesTheFocusItGivesBack()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FocusApp();
        using HeadlessHost host = Open(fonts, app);
        host.Key(Keys.Tab);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Focus the name");
        host.Key(Keys.D, KeyModifiers.Ctrl);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Done");
        await Assert.That(app.AppTree.FocusRingShown).IsTrue();

        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Focus the name");
        await Assert.That(app.AppTree.FocusRingShown).IsTrue();
    }

    [Test]
    public async Task AnArrowInADialogShowsTheRing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FocusApp();
        using HeadlessHost host = Open(fonts, app);
        host.Click("Settings", Role.Button);
        host.Settle();
        await Assert.That(app.AppTree.FocusRingShown).IsFalse();
        host.Key(Keys.Down);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Done");
        await Assert.That(app.AppTree.FocusRingShown).IsTrue();
    }

    [Test]
    public async Task ArrowsMovingAFieldsCaretLeaveTheRingHidden()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FocusApp();
        using HeadlessHost host = Open(fonts, app);
        host.Click("Name", Role.TextField);
        host.Type("Ada");
        host.Key(Keys.Left);
        host.Key(Keys.Home);
        host.Key(Keys.Right);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Name");
        await Assert.That(app.AppTree.FocusRingShown).IsFalse();
    }

    [Test]
    public async Task AShortcutOrAModifierLeavesTheRingHidden()
    {
        // F11 for focus mode, or Ctrl pressed and let go, moves no focus: what the app focuses a second after a click
        // still shows no ring.
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FocusApp();
        using HeadlessHost host = Open(fonts, app);
        host.Click("Focus the name later", Role.Button);
        host.Key(Keys.F11);
        host.Key(LeftCtrl);
        host.Advance(1.5);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Name");
        await Assert.That(app.AppTree.FocusRingShown).IsFalse();
    }

    [Test]
    public async Task ADialogOpenAtStartShowsNoRingUntilATab()
    {
        // A dialog that opens by itself, a "Recover unsaved work" at launch, with nothing pressed yet.
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FocusApp { Open = true };
        using HeadlessHost host = Open(fonts, app);
        await Assert.That(host.Focused?.Name).IsEqualTo("Done");
        await Assert.That(app.AppTree.FocusRingShown).IsFalse();

        host.Key(Keys.Tab);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Done"); // the only control, Tab stays on it
        await Assert.That(app.AppTree.FocusRingShown).IsTrue();
    }

    private const int LeftCtrl = (1 << 30) | 224; // SDL's key code for the left Ctrl
}
