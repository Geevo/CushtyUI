using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// An app that looks like a web page shows the hand over what it can click, as a chat app's buttons, rows and menu items
/// do; a desktop app keeps the arrow. A chat app port showed the arrow everywhere, there being no way to ask.
/// </summary>
internal sealed partial class ClickCursorApp : UiApp
{
    private readonly TextEditor _name = new();

    public ClickCursorApp(PointerCursor clickCursor) => ClickCursor = clickCursor;

    [Command]
    private void Save()
    {
    }

    protected override void Render(Ui<Command> ui)
    {
        using (ui.Column(key: 1, gap: 8, padding: 16))
        {
            ui.Button(SaveCommand, "Save", key: 2);
            ui.Button(SaveCommand, "Sent", key: 3, disabled: true);
            using (ui.Row(key: 4, role: Role.Button, label: "Thread", onClick: SaveCommand, padding: 8))
                ui.Text("Plan the invoice export", key: 5);
            ui.Text("Just words", key: 6);
            ui.TextField(_name, "Name", key: 7, label: "Name", width: 200);
            ui.Button(SaveCommand, "Drag me", key: 8, cursor: PointerCursor.Grab);
        }
    }
}

public class ClickCursorTests
{
    private static PointerCursor Over(HeadlessHost host, string name, Role role = Role.None)
    {
        SemanticNode node = role == Role.None ? host.Find(name) : host.Find(name, role);
        host.PointerMove(node.Bounds.X + node.Bounds.Width / 2, node.Bounds.Y + node.Bounds.Height / 2);
        host.Settle();
        return host.TextInput.Cursor;
    }

    [Test]
    public async Task AWebLikeAppShowsTheHandOverWhatItCanClick()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new ClickCursorApp(PointerCursor.Pointer),
            new HeadlessOptions { Width = 400, Height = 320, Fonts = fonts, Render = false });
        host.Settle();
        await Assert.That(Over(host, "Save")).IsEqualTo(PointerCursor.Pointer);
        await Assert.That(Over(host, "Thread")).IsEqualTo(PointerCursor.Pointer);
        await Assert.That(Over(host, "Sent")).IsEqualTo(PointerCursor.Default);
        await Assert.That(Over(host, "Just words")).IsEqualTo(PointerCursor.Default);
        await Assert.That(Over(host, "Name", Role.TextField)).IsEqualTo(PointerCursor.Text);
        await Assert.That(Over(host, "Drag me")).IsEqualTo(PointerCursor.Grab);
    }

    [Test]
    public async Task ADesktopAppKeepsTheArrowOverButtons()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new ClickCursorApp(PointerCursor.Default),
            new HeadlessOptions { Width = 400, Height = 320, Fonts = fonts, Render = false });
        host.Settle();
        await Assert.That(Over(host, "Save")).IsEqualTo(PointerCursor.Default);
        await Assert.That(Over(host, "Thread")).IsEqualTo(PointerCursor.Default);
    }
}
