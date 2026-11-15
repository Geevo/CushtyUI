using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public class DialogFocusTests
{
    // Buttons that open one of three dialogs, all described under one key: one with a field, a confirm, a message box.
    private sealed class DialogsApp(bool toasts) : UiApp<SubMsg>
    {
        public int Open;
        private readonly TextEditor _name = new("Note");
        private readonly ToastState _toasts = new();
        private readonly RichTextState _rich = new();
        protected override void Render(Ui<SubMsg> ui)
        {
            ui.Root.Fill(ui.Theme.Background).Padding(20).Gap(8);
            ui.Button(new SubMsg(1, 1), "Rename").Key(1);
            ui.Button(new SubMsg(1, 2), "Delete").Key(2);
            ui.Button(new SubMsg(1, 3), "About").Key(3);
            switch (Open)
            {
                case 1:
                    using (ui.Dialog().Key(900).OnDismiss(new SubMsg(0)).Label("Rename").Begin())
                    {
                        ui.TextField(_name).Key("name").Label("Name");
                        ui.Button(new SubMsg(0), "Save", ButtonKind.Primary).Key(2).Default();
                    }
                    break;
                case 2: ui.Confirm("Delete it?", "It goes for good.", "Delete", new SubMsg(0), new SubMsg(0), ButtonKind.Destructive).Key(900); break;
                case 3: ui.MessageBox("About", "A test.", new SubMsg(0)).Key(900); break;
                case 4:
                    using (ui.Dialog().Key(900).OnDismiss(new SubMsg(0)).Label("Reply").Begin())
                        ui.RichTextEditor(_rich, new SubMsg(5)).Key("rich").Label("Message").Height(80);
                    break;
            }
            if (toasts) ui.Toasts(_toasts, new SubMsg(0));
        }
        protected override void Update(UiContext ui, SubMsg m) { if (m.Act != 5) Open = m.Act == 1 ? m.Arg : 0; }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task EachDialogTakesTheFocusWhenItOpensWhateverWasOpenBefore(bool toasts)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new DialogsApp(toasts);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 640, Height = 480, Fonts = fonts });
        host.Settle();
        (string Opener, string Focus)[] steps = [("Rename", "Name"), ("Delete", "Cancel"), ("About", "OK"), ("Delete", "Cancel"), ("Rename", "Name"), ("About", "OK")];
        foreach ((string opener, string focus) in steps)
        {
            host.Click(opener, Role.Button);
            host.Settle();
            await Assert.That(host.Focused?.Name).IsEqualTo(focus);
            host.Key(Keys.Escape);
            host.Settle();
            await Assert.That(app.Open).IsEqualTo(0);
        }
    }

    [Test]
    public async Task EscapeInARichTextFieldInADialogClosesTheDialog()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new DialogsApp(false) { Open = 4 };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 640, Height = 480, Fonts = fonts });
        host.Settle();
        host.Focus("Message", Role.TextField);
        host.Type("Hello");
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Message");
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(app.Open).IsEqualTo(0);
    }

    // A window used as a dialog: a field, a multi-line note, Cancel and a default Export; a menu that opens on Menu.
    private sealed class ExportWindowApp : UiApp<SubMsg>
    {
        public int Exports, Cancels;
        public bool MenuOpen;
        private readonly TextEditor _name = new("Note"), _note = new() { Multiline = true };
        protected override void Render(Ui<SubMsg> ui)
        {
            ui.Root.Fill(ui.Theme.Background).Padding(20).Gap(8);
            ui.TextField(_name).Key("name").Label("Name");
            ui.TextField(_note).Key("note").Label("Note").Height(60);
            using (ui.Button(new SubMsg(3), "Menu").Key(3).Begin())
                if (MenuOpen)
                    using (ui.Menu().OnDismiss(new SubMsg(4)).Begin())
                        ui.MenuItem(new SubMsg(4), "Close").Key(1);
            ui.Button(new SubMsg(1), "Cancel").Key(4);
            ui.Button(new SubMsg(2), "Export", ButtonKind.Primary).Key(5).Default();
        }
        protected override void Update(UiContext ui, SubMsg m)
        {
            if (m.Act == 1) Cancels++;
            else if (m.Act == 2) Exports++;
            else MenuOpen = m.Act == 3;
        }
    }

    [Test]
    public async Task AWindowsDefaultButtonTakesEnterWhenNoDialogOrPopupIsOpen()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ExportWindowApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 360, Fonts = fonts });
        host.Settle();
        host.Key(Keys.Enter); host.Settle(); // nothing focused
        await Assert.That(app.Exports).IsEqualTo(1);
        host.Focus("Name", Role.TextField);
        host.Key(Keys.Enter); host.Settle(); // a line field
        await Assert.That(app.Exports).IsEqualTo(2);
        host.Focus("Note", Role.TextField);
        host.Key(Keys.Enter); host.Settle(); // a new line, not the default
        await Assert.That(app.Exports).IsEqualTo(2);
        host.Focus("Cancel", Role.Button);
        host.Key(Keys.Enter); host.Settle(); // the focused button
        await Assert.That((app.Exports, app.Cancels)).IsEqualTo((2, 1));
        host.Click("Menu", Role.Button); host.Settle();
        await Assert.That(app.MenuOpen).IsTrue();
        host.Key(Keys.Enter); host.Settle(); // the menu's
        await Assert.That(app.Exports).IsEqualTo(2);
    }
}
