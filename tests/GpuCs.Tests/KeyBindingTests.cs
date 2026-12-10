using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// A search field binding its keys one at a time, as a page does, in a column binding one of its own.
internal sealed partial class KeyBindingApp : ComponentApp
{
    public const int Enter = 1, ShiftEnter = 2, CancelReply = 3, Refresh = 4;

    public readonly TextEditor Search = new();
    public readonly List<int> Ran = [];
    public bool Replying = true;

    protected override void Render()
    {
        using (Column(id: "outer").Pad(16).Gap(8).OnKey(Keys.F5, RunCommand(Refresh)))
        {
            Command? cancel = Replying ? RunCommand(CancelReply) : null;
            TextField(Search, "Search", id: "search")
                .OnKey(Keys.Enter, RunCommand(Enter))
                .OnKey(Keys.Enter, KeyModifiers.Shift, RunCommand(ShiftEnter))
                .OnKey(Keys.Escape, cancel);
        }
    }

    [Command]
    private void Run(int what) => Ran.Add(what);
}

public class KeyBindingTests
{
    // Each bound key runs its own command, the keypad's Enter as Enter; a key the field doesn't bind goes on to the
    // column around it; and Escape, bound to a command only while there's a reply, otherwise leaves the field as a
    // field's Escape does.
    [Test]
    public async Task EachKeyRunsItsCommandAndAnUnboundOneGoesOn()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new KeyBindingApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 160, Fonts = fonts });
        host.Settle();
        host.Key(Keys.Tab);
        host.Settle();
        await Assert.That(host.Find("Search").Is(SemanticState.Focused)).IsTrue();

        host.Key(Keys.Enter);
        host.Key(Keys.KeypadEnter);
        host.Key(Keys.Enter, KeyModifiers.Shift);
        host.Key(Keys.F5);
        host.Key(Keys.Escape);
        host.Settle();
        int[] expected =
        [
            KeyBindingApp.Enter, KeyBindingApp.Enter, KeyBindingApp.ShiftEnter, KeyBindingApp.Refresh,
            KeyBindingApp.CancelReply,
        ];
        await Assert.That(string.Join(",", app.Ran)).IsEqualTo(string.Join(",", expected));
        await Assert.That(host.Find("Search").Is(SemanticState.Focused)).IsTrue()
            .Because("an Escape bound to a command is the command's, and the field keeps the focus");

        app.Replying = false;
        app.Invalidate();
        host.Settle();
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(app.Ran.Count).IsEqualTo(expected.Length);
        await Assert.That(host.Find("Search").Is(SemanticState.Focused)).IsFalse()
            .Because("with nothing bound to Escape, the field's own Escape leaves it");
    }
}
