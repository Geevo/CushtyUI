using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// An app that looks like a web page shows the hand over what it can click, as a web page's buttons, rows and menu
/// items do; a desktop app keeps the arrow.
/// </summary>
internal sealed partial class ClickCursorApp : ComponentApp
{
    private readonly TextEditor _name = new();

    public ClickCursorApp(PointerCursor clickCursor) => ClickCursor = clickCursor;

    [Command]
    private void Save()
    {
    }

    protected override void Render()
    {
        using (Column(id: 1).Pad(16).Gap(8))
        {
            Button("Save", SaveCommand, id: 2);
            Button("Sent", SaveCommand, id: 3).Disabled();
            using (Row(id: 4, role: Role.Button, label: "Thread").Pad(8).OnClick(SaveCommand))
            {
                Text("Plan the invoice export", id: 5);
            }

            Text("Just words", id: 6);
            TextField(_name, "Name", id: 7, label: "Name").Width(200);
            Button("Drag me", SaveCommand, id: 8).Cursor(PointerCursor.Grab);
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

    // A text field's scrollbar takes the pointer as any scroller's does: the arrow shows on it, the I-beam beside it.
    [Test]
    public async Task TheArrowShowsOnAFieldsScrollbar()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var notes = new TextEditor { Multiline = true };
        notes.SetText(string.Join("\n", Enumerable.Range(1, 40).Select(line => $"line {line}")));
        var app = new SceneApp(ui =>
        {
            ui.Root.Pad(16);
            ui.TextField(notes, "Notes").Size(300, 120).Label("Notes");
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        host.Settle();
        RectF field = host.Find("Notes", Role.TextField).Bounds;
        host.PointerMove(field.Right - 5, field.Center.Y);
        host.Settle();
        await Assert.That(host.TextInput.Cursor).IsEqualTo(PointerCursor.Default);
        host.PointerMove(field.Center.X, field.Center.Y);
        host.Settle();
        await Assert.That(host.TextInput.Cursor).IsEqualTo(PointerCursor.Text);
    }
}
