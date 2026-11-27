using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// Linux's primary selection: text selected in a field, a rich editor or a page is offered once the selection is
/// made, and a middle click in a field pastes it where it lands.
/// </summary>
public class PrimarySelectionTests
{
    private enum Act { Edited, RichEdited }

    private sealed class FormApp : UiApp<Act>
    {
        public readonly TextEditor Name = new() { Value = "hello world" };
        public readonly TextEditor Note = new() { Value = "abc" };
        public readonly TextEditor Secret = new() { Value = "secret" };
        public readonly RichTextState Body = new("body");
        public int Edits, RichEdits;

        protected override void Render(Ui<Act> ui)
        {
            ui.Root.Padding(16).Gap(8).AlignItems(Align.Start);
            ui.TextField(Name, key: 1, label: "Name", width: 240, onChange: Act.Edited);
            ui.TextField(Note, key: 2, label: "Note", width: 240, onChange: Act.Edited);
            ui.PasswordField(Secret, key: 3, label: "Secret", width: 240);
            using (ui.Column(key: 4, width: 300).Selectable())
            {
                ui.Text("Selectable words here", key: 1);
            }

            ui.RichTextEditor(Body, Act.RichEdited, key: 5, label: "Body", width: 300, height: 60);
            ui.Box(key: 6, width: 100, height: 20);
        }

        protected override void Update(UiContext ui, Act message)
        {
            if (message == Act.Edited)
            {
                Edits++;
            }
            else
            {
                RichEdits++;
            }
        }
    }

    private static HeadlessHost Open(FormApp app, FontLibrary fonts)
    {
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 500, Height = 400, Fonts = fonts });
        host.Settle();
        return host;
    }

    // Nothing was offered: a middle click in another app found nothing of ours, and one here pasted nothing.
    [Test]
    public async Task AFieldsSelectionIsOfferedWhenTheDragEnds()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FormApp();
        using HeadlessHost host = Open(app, fonts);
        RectF name = host.Find("Name").Bounds;
        host.DragTo(name.X + 4, name.Center.Y, name.Right - 4, name.Center.Y, release: false);
        await Assert.That(host.TextInput.PrimarySelection).IsEqualTo(""); // not on each step of the drag
        host.PointerUp(name.Right - 4, name.Center.Y);
        host.Settle();
        await Assert.That(app.Name.HasSelection).IsTrue();
        await Assert.That(host.TextInput.PrimarySelection).IsEqualTo(app.Name.SelectedText.ToString());
        await Assert.That(host.TextInput.PrimarySelection).IsEqualTo("hello world");

        // Another app takes the primary selection; the same text selected again here is offered again.
        host.TextInput.PrimarySelection = "elsewhere";
        host.Key(Keys.Right);
        host.Key('a', KeyModifiers.Ctrl);
        host.Settle();
        await Assert.That(host.TextInput.PrimarySelection).IsEqualTo("hello world");

        // A password field's selection never is.
        host.TextInput.PrimarySelection = "elsewhere";
        host.Click("Secret");
        host.Key('a', KeyModifiers.Ctrl);
        host.Settle();
        await Assert.That(app.Secret.HasSelection).IsTrue();
        await Assert.That(host.TextInput.PrimarySelection).IsEqualTo("elsewhere");
    }

    [Test]
    public async Task AMiddleClickInAFieldPastesThePrimarySelectionWhereItLands()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FormApp();
        using HeadlessHost host = Open(app, fonts);
        host.TextInput.PrimarySelection = "xyz";
        RectF note = host.Find("Note").Bounds;
        host.MiddleClick(note.Right - 4, note.Center.Y); // past its text: at the end
        host.Settle();
        await Assert.That(app.Note.Value).IsEqualTo("abcxyz");
        await Assert.That(app.Edits).IsEqualTo(1);
        await Assert.That(host.Focused?.Name).IsEqualTo("Note");

        host.MiddleClick(note.X + 2, note.Center.Y); // before its first letter
        host.Settle();
        await Assert.That(app.Note.Value).IsEqualTo("xyzabcxyz");

        // In a rich editor too; on what takes no text, nothing.
        RectF body = host.Find("Body").Bounds;
        host.MiddleClick(body.Right - 8, body.Y + 10);
        host.Settle();
        await Assert.That(app.Body.ToPlainText()).IsEqualTo("bodyxyz");
        await Assert.That(app.RichEdits).IsGreaterThan(0);

        RectF words = host.Find("Selectable words here").Bounds;
        host.MiddleClick(words.Center.X, words.Center.Y);
        host.Settle();
        await Assert.That(app.Edits).IsEqualTo(2);

        // An empty primary selection pastes nothing and leaves the caret where it was.
        host.TextInput.PrimarySelection = "";
        host.MiddleClick(note.Right - 4, note.Center.Y);
        host.Settle();
        await Assert.That(app.Note.Value).IsEqualTo("xyzabcxyz");
    }

    // Selected text on a page is offered as a field's is.
    [Test]
    public async Task APagesSelectionIsOfferedToo()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FormApp();
        using HeadlessHost host = Open(app, fonts);
        RectF words = host.Find("Selectable words here").Bounds;
        host.DragTo(words.X + 1, words.Center.Y, words.Right + 20, words.Center.Y);
        host.Settle();
        await Assert.That(host.TextInput.PrimarySelection).IsEqualTo("Selectable words here");
    }
}
