using GpuCs.Hosting;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// `dump focus` printed the whole tree, the word taken for nothing; `expect "Name"` with no check said only that it
// needed more arguments. Now the one prints the focused element and what's in it, and the other says what may follow.
public partial class ScriptUsageTests
{
    private sealed partial class FormApp : App
    {
        private readonly TextEditor _name = new();

        protected override void Render()
        {
            using (Content("Form").Pad(16).Gap(12))
            {
                using (Field("Name"))
                {
                    TextField(_name);
                }

                Button("Save", SaveCommand);
            }
        }

        [Command]
        private void Save()
        {
        }
    }

    [Test]
    public async Task DumpFocusPrintsTheFocusedElementAlone()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var options = new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts };
        using var host = new HeadlessHost(new FormApp(), options);
        host.Settle();
        string none = HeadlessScriptTests.Run(host, "dump focus\n");
        await Assert.That(none).Contains("Nothing has focus");

        string focused = HeadlessScriptTests.Run(host, "click \"Name\" textfield\ndump focus\n");
        await Assert.That(focused).Contains("textfield \"Name\"");
        await Assert.That(focused).DoesNotContain("button \"Save\"");
        await Assert.That(HeadlessScriptTests.Run(host, "dump focused\n")).Contains("dump [all] [focus] [full]");
    }

    [Test]
    public async Task ExpectWithNoCheckSaysWhatMayFollow()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var options = new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts };
        using var host = new HeadlessHost(new FormApp(), options);
        host.Settle();
        foreach (string script in (string[])["expect \"Name\"\n", "expect \"Name\" textfield\n"])
        {
            string said = HeadlessScriptTests.Run(host, script);
            await Assert.That(said).Contains("the check one of checked unchecked");
            await Assert.That(said).Contains("textfield");
            await Assert.That(said).DoesNotContain("needs more arguments");
        }
    }
}
