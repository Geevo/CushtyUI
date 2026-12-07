using GpuCs.Desktop;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// What a page reaches through its <see cref="UiContext"/> beyond its own window: the clipboard, and whether a person
/// is watching. A Copy command had to find the clipboard on <c>ui.TextInput</c>, a text field's host, and an app
/// read <c>--headless</c> from its own arguments to keep a script from opening a file manager on the desktop.
/// </summary>
public class UiContextTests
{
    private enum Msg { Copy, Paste }

    private sealed class CopyingApp : UiApp<Msg>
    {
        public string Pasted = "";
        public bool Headless;

        protected override void Render(Ui<Msg> ui)
        {
            using (ui.Row().Gap(8))
            {
                ui.Button("Copy", Msg.Copy);
                ui.Button("Paste", Msg.Paste);
            }
        }

        protected override void Update(UiContext ui, Msg message)
        {
            Headless = ui.IsHeadless;
            if (message == Msg.Copy)
            {
                ui.SetClipboardText("d41d8cd98f00b204e9800998ecf8427e  empty.txt");
            }
            else
            {
                Pasted = ui.ClipboardText();
            }
        }
    }

    [Test]
    public async Task APageCopiesAndPastesThroughItsContextAndKnowsItRunsHeadless()
    {
        var app = new CopyingApp();
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 240, Height = 80, Fonts = fonts });
        host.Settle();
        host.Click("Copy", Role.Button);
        await Assert.That(host.TextInput.Clipboard).IsEqualTo("d41d8cd98f00b204e9800998ecf8427e  empty.txt");
        await Assert.That(app.Headless).IsTrue();

        host.TextInput.Clipboard = "pasted from another app";
        host.Click("Paste", Role.Button);
        await Assert.That(app.Pasted).IsEqualTo("pasted from another app");

        host.TextInput.Clipboard = "from\r\nWindows\rand an old Mac";
        host.Click("Paste", Role.Button);
        await Assert.That(app.Pasted).IsEqualTo("from\nWindows\nand an old Mac");
    }
}
