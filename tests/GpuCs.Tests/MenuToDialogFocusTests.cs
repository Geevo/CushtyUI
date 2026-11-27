using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>A menu item that opens a dialog: closing the dialog puts the focus back on what opened the menu.</summary>
public class MenuToDialogFocusTests
{
    private enum Act { Toggle, Rename, Close }

    private sealed class RenameApp : UiApp<Act>
    {
        public bool MenuOpen, DialogOpen;

        protected override void Render(Ui<Act> ui)
        {
            ui.Root.Padding(16).Gap(8).AlignItems(Align.Start);
            ui.Button(Act.Close, "Before", key: 1);
            using (ui.Button(Act.Toggle, "Actions", key: 2).Begin())
            {
                if (MenuOpen)
                {
                    using (ui.Menu(key: "menu", onDismiss: Act.Toggle))
                    {
                        ui.MenuItem(Act.Rename, "Rename", key: 1);
                    }
                }
            }

            if (DialogOpen)
            {
                using (ui.Dialog(key: "dialog", label: "Rename", onDismiss: Act.Close, padding: 16, gap: 8))
                {
                    ui.Text("A new name");
                    ui.Button(Act.Close, "Done", key: 1);
                }
            }
        }

        protected override void Update(UiContext ui, Act message)
        {
            switch (message)
            {
                case Act.Toggle:
                    MenuOpen = !MenuOpen;
                    break;
                case Act.Rename:
                    MenuOpen = false;
                    DialogOpen = true;
                    break;
                case Act.Close:
                    DialogOpen = false;
                    break;
            }
        }
    }

    // The menu closed and the dialog opened in one render: the dialog took as its way back the focus as it stood,
    // on the menu's item, which was gone, so closing it left nothing focused and Tab started from the window's top.
    [Test]
    public async Task ClosingTheDialogFocusesWhatOpenedTheMenu()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RenameApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        host.Key(Keys.Tab);
        host.Key(Keys.Tab);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Actions");

        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.MenuOpen).IsTrue();
        await Assert.That(host.Focused?.Name).IsEqualTo("Rename");

        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That((app.MenuOpen, app.DialogOpen)).IsEqualTo((false, true));

        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(app.DialogOpen).IsFalse();
        await Assert.That(host.Focused?.Name).IsEqualTo("Actions");
    }
}
