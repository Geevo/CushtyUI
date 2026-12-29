using CushtyUI.Hosting;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// ClearFocus() in a command: a chat's box put away once its message is sent, a search left.
public partial class ClearFocusTests
{
    private sealed partial class DraftApp : App
    {
        public readonly TextEditor Draft = new();
        public readonly TextEditor Name = new();
        public int FocusChanges;

        protected override void Render()
        {
            using (Content("Chat").Pad(16).Gap(12))
            {
                TextField(Name, label: "Name", id: "name");
                TextField(Draft, label: "Message", id: "message")
                    .OnFocusChange(MovedCommand)
                    .OnKey(Keys.Enter, SendCommand)
                    .OnKey(Keys.F2, SendAndRenameCommand)
                    .OnKey(Keys.F3, RenameAndSendCommand);
            }
        }

        [Command]
        private void Moved() => FocusChanges++;

        [Command]
        private void Send()
        {
            Draft.Value = "";
            ClearFocus();
        }

        [Command]
        private void SendAndRename()
        {
            ClearFocus();
            Focus("name");
        }

        [Command]
        private void RenameAndSend()
        {
            Focus("name");
            ClearFocus();
        }
    }

    private static HeadlessHost Open(DraftApp app, FontLibrary fonts)
    {
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        host.Click("Message", Role.TextField);
        host.Settle();
        return host;
    }

    [Test]
    public async Task ClearingTheFocusLeavesTheFieldAndTabStartsFromTheTop()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new DraftApp();
        using HeadlessHost host = Open(app, fonts);
        await Assert.That(host.Focused?.Name).IsEqualTo("Message");
        await Assert.That(app.FocusChanges).IsEqualTo(1);

        host.Type("hello");
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(host.Focused is null).IsTrue();
        await Assert.That(app.FocusChanges).IsEqualTo(2).Because("the field hears that it lost the focus");

        host.Type("lost");
        host.Settle();
        await Assert.That(app.Draft.Value).IsEqualTo("").Because("no field has the keyboard");

        host.Key(Keys.Tab);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Name");
    }

    [Test]
    public async Task TheLaterOfClearFocusAndFocusCounts()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new DraftApp();
        using HeadlessHost host = Open(app, fonts);
        host.Key(Keys.F2);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Name");

        host.Click("Message", Role.TextField);
        host.Key(Keys.F3);
        host.Settle();
        await Assert.That(host.Focused is null).IsTrue();
    }
}
