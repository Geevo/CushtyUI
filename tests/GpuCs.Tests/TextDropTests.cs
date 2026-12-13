using GpuCs.Desktop;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

public class TextDropTests
{
    // What's dropped on a text field goes where it's dropped: Drag.TextIndex is the place in the field's text under
    // the pointer, its wrapping and scrolling counted, the place a click there puts the caret. Off the field it is -1.
    [Test]
    public async Task ADropOnAWrappedScrolledFieldSaysWhereInItsTextItLands()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var notes = new TextEditor() { Multiline = true };
        int dropped = -2;
        SceneApp? app = null;
        app = new SceneApp(
            ui =>
            {
                using (ui.Column().Id(1).Pad(16).Gap(16))
                {
                    ui.TextField(notes, "Notes").Id(1).Size(300, 118).Label("Notes").OnFileDrop(Msg.Inner);
                    ui.Box().Id(2).Size(300, 40).Role(Role.Group).Label("Elsewhere").OnFileDrop(Msg.Remove);
                }
            },
            message => dropped = app!.Drag.TextIndex);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 260, Fonts = fonts });
        host.Settle();
        string line = "Fields grow with what is typed into them when they are multiline, and scroll once they reach "
            + "their height. ";
        host.TypeInto("Notes", string.Concat(Enumerable.Repeat(line, 8)));
        host.Settle();
        int end = notes.Caret;
        RectF field = host.Find("Notes", Role.TextField).Bounds;
        float x = field.X + 120, y = field.Y + 60;

        host.BeginExternalDrop(x, y);
        host.Settle();
        int over = app.Drag.TextIndex;
        host.DropHeldText("dropped");
        host.Settle();
        host.Click(x, y);
        host.Settle();
        await Assert.That(over).IsGreaterThan(0).And.IsLessThan(end);
        await Assert.That(dropped).IsEqualTo(over);
        await Assert.That(notes.Caret).IsEqualTo(over);

        RectF elsewhere = host.Find("Elsewhere").Bounds;
        host.DropText(elsewhere.Center.X, elsewhere.Center.Y, "dropped");
        host.Settle();
        await Assert.That(dropped).IsEqualTo(-1);
    }
}
