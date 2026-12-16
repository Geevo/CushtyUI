using System.Numerics;
using GpuCs.Hosting;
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

    // While the drag is over the field, the caret shows where the drop would land, as a native editor's does; the
    // field's own caret and selection are left as they were and the caret is back once the drag leaves. Over a field
    // without the focus the caret shows the same way and is gone after.
    [Test]
    public async Task TheCaretShowsWhereADropWouldLandAndComesBackAfter()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var notes = new TextEditor() { Multiline = true };
        var title = new TextEditor();
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Id(1).Pad(16).Gap(16))
            {
                ui.TextField(notes, "Notes").Id(1).Size(300, 118).Label("Notes").OnFileDrop(Msg.Inner);
                ui.TextField(title, "Title").Id(2).Width(300).Label("Title").OnFileDrop(Msg.Remove);
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 260, Fonts = fonts });
        host.Settle();
        host.TypeInto("Notes", "One line, then another line, and a third that wraps past the edge of the field.");
        host.Key(Keys.A, KeyModifiers.Ctrl);
        host.Settle();
        int selected = notes.SelectionEnd - notes.SelectionStart;
        host.Compositor.TryGetCaret(out int own, out Vector3 before);
        int highlights = host.Compositor.DecorationCount(own);
        RectF field = host.Find("Notes", Role.TextField).Bounds;
        float x = field.X + 60, y = field.Y + 20;

        host.BeginExternalDrop(x, y);
        host.Settle();
        await Assert.That(host.Compositor.TryGetCaret(out int over, out Vector3 dropAt)).IsTrue();
        await Assert.That(over).IsEqualTo(own);
        await Assert.That(dropAt).IsNotEqualTo(before);
        await Assert.That(host.Compositor.DecorationCount(own)).IsEqualTo(highlights);
        host.LeaveExternalDrag();
        host.Settle();
        host.Compositor.TryGetCaret(out int back, out Vector3 after);
        await Assert.That((back, after)).IsEqualTo((own, before));
        await Assert.That(notes.SelectionEnd - notes.SelectionStart).IsEqualTo(selected);

        // Where a click there puts the caret.
        host.Click(x, y);
        host.Settle();
        host.Compositor.TryGetCaret(out _, out Vector3 clicked);
        await Assert.That(clicked).IsEqualTo(dropAt);

        // Over the title, which hasn't the focus, and then off both fields: the notes' caret is back.
        RectF titleField = host.Find("Title", Role.TextField).Bounds;
        host.BeginExternalDrop(titleField.X + 20, titleField.Center.Y);
        host.Settle();
        host.Compositor.TryGetCaret(out int onTitle, out _);
        await Assert.That(onTitle).IsNotEqualTo(own);
        host.LeaveExternalDrag();
        host.Settle();
        host.Compositor.TryGetCaret(out int restored, out Vector3 again);
        await Assert.That((restored, again)).IsEqualTo((own, clicked));
    }
}
