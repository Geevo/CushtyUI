using GpuCs.Diagnostics;
using GpuCs.Hosting;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

public class ReadOnlyTests
{
    // A Markdown task ticked in a document was a disabled checkbox, dimmed to the theme's disabled opacity and read as
    // unavailable. ReadOnly() takes no input as Disabled() does but keeps the checkbox's colours, and a screen reader
    // hears it read-only.
    [Test]
    public async Task AReadOnlyCheckboxTakesNoClickAndIsNotDimmed()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        int clicked = 0;
        var app = new SceneApp(
            ui =>
            {
                ui.Root.Pad(16).Gap(8);
                ui.Checkbox("Shipped", true, Msg.Toggle).Id(1);
                ui.Checkbox("Reviewed", true, Msg.Toggle).Id(2).ReadOnly();
                ui.Checkbox("Archived", true, Msg.Toggle).Id(3).Disabled();
            },
            message => clicked++);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts });
        host.Settle();

        SemanticNode readOnly = host.Find("Reviewed", Role.Checkbox);
        await Assert.That(readOnly.Is(SemanticState.ReadOnly)).IsTrue();
        await Assert.That(readOnly.Is(SemanticState.Disabled)).IsFalse();
        await Assert.That(readOnly.Is(SemanticState.Checked)).IsTrue();
        await Assert.That(host.Find("Archived", Role.Checkbox).Is(SemanticState.Disabled)).IsTrue();

        host.Click(readOnly.Bounds.Center.X, readOnly.Bounds.Center.Y);
        host.Settle();
        await Assert.That(clicked).IsEqualTo(0);
        RectF live = host.Find("Shipped", Role.Checkbox).Bounds;
        host.Click(live.Center.X, live.Center.Y);
        await Assert.That(clicked).IsEqualTo(1);

        // The ticked box's fill: the same in the read-only checkbox as in the live one, fainter in the disabled one.
        RgbaImage shot = host.Capture();
        string Tick(string name)
        {
            RectF box = host.Find(name, Role.Checkbox).Bounds;
            return Convert.ToHexString(shot.Pixel((int)box.X + 6, (int)box.Center.Y));
        }

        await Assert.That(Tick("Reviewed")).IsEqualTo(Tick("Shipped"));
        await Assert.That(Tick("Archived")).IsNotEqualTo(Tick("Shipped"));
        await Assert.That(host.Check()).IsEmpty();
    }

    // A field showing code to read had no read-only form: Disabled() took selection, copying and scrolling with the
    // edits. ReadOnly() on a field keeps it focusable, selectable, copyable and scrollable, its line numbers left out
    // of what is copied, and its editor refuses every edit: typing, Backspace, Delete, Enter, paste, cut, undo and a
    // drop.
    [Test]
    public async Task AReadOnlyFieldIsSelectedAndCopiedButNotEdited()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var code = new TextEditor { Multiline = true };
        string text = string.Join("\n", Enumerable.Range(1, 40).Select(line => $"let value{line} = {line};"));
        code.SetText(text);
        var app = new SceneApp(ui =>
        {
            ui.Root.Pad(16);
            ui.TextField(code, "Code").Size(300, 150).LineNumbers().Label("Code").ReadOnly();
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        host.Settle();
        SemanticNode field = host.Find("Code", Role.TextField);
        await Assert.That(field.Is(SemanticState.ReadOnly)).IsTrue();
        await Assert.That(field.Is(SemanticState.Disabled)).IsFalse();

        // Selected and copied: a triple click takes line 2, Ctrl+C copies it without its number.
        RectF bounds = field.Bounds;
        float second = bounds.Y + 6 + 26;
        host.Click(bounds.X + 80, second);
        host.Click(bounds.X + 80, second, clicks: 2);
        host.Click(bounds.X + 80, second, clicks: 3);
        host.Settle();
        await Assert.That(app.Tree.FocusedVisualId).IsEqualTo(field.VisualId);
        host.Key('c', KeyModifiers.Ctrl);
        await Assert.That(host.TextInput.Clipboard).IsEqualTo("let value2 = 2;\n");

        // Not edited, by any key, a paste, a cut, undo or a drop.
        host.Type("x");
        host.Key(Keys.Backspace);
        host.Key(Keys.Delete);
        host.Key(Keys.Enter);
        host.Key('v', KeyModifiers.Ctrl);
        host.Key('x', KeyModifiers.Ctrl);
        host.Key('z', KeyModifiers.Ctrl);
        host.DropText(bounds.X + 80, second, "dropped");
        host.Settle();
        await Assert.That(code.Text.ToString()).IsEqualTo(text);

        // Scrolled by the wheel, and by the keys that move the caret.
        host.Wheel(bounds.Center.X, bounds.Center.Y, 0, 200);
        host.Settle();
        host.Snapshot.TryGetScrollOffset(field.VisualId, out System.Numerics.Vector2 offset);
        await Assert.That(offset.Y).IsGreaterThan(100f);
        host.Key(Keys.End, KeyModifiers.Ctrl);
        await Assert.That(code.Caret).IsEqualTo(text.Length);
        await Assert.That(host.Check()).IsEmpty();
    }

    // A read-only field drew a blinking caret where nothing typed could go. It draws none, clicked or moved by the
    // keys, its selection still drawn; made editable again, it draws one.
    [Test]
    public async Task AReadOnlyFieldDrawsNoCaret()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var notes = new TextEditor();
        notes.SetText("Read me, don't write me");
        bool readOnly = true;
        var app = new SceneApp(ui =>
        {
            ui.Root.Pad(16);
            ui.TextField(notes, "Notes").Width(300).Label("Notes").ReadOnly(readOnly);
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 120, Fonts = fonts });
        host.Settle();
        SemanticNode field = host.Find("Notes", Role.TextField);
        host.Click(field.Bounds.X + 40, field.Bounds.Center.Y);
        host.Settle();
        await Assert.That(app.Tree.FocusedVisualId).IsEqualTo(field.VisualId);
        await Assert.That(host.Compositor.TryGetCaret(out _, out _)).IsFalse();

        host.Key(Keys.End, KeyModifiers.Shift);
        host.Settle();
        await Assert.That(notes.HasSelection).IsTrue();
        await Assert.That(host.Compositor.TryGetCaret(out _, out _)).IsFalse();
        await Assert.That(host.Compositor.DecorationCount(field.VisualId)).IsGreaterThan(0);

        readOnly = false;
        app.Rerender();
        host.Settle();
        await Assert.That(host.Compositor.TryGetCaret(out int shown, out _)).IsTrue();
        await Assert.That(shown).IsEqualTo(field.VisualId);
    }
}
