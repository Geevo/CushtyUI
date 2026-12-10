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
    private const string Tagged = "tagged";

    public readonly TextEditor Search = new();
    public readonly List<int> Ran = [];
    public bool Replying = true;
    public int Moved, Tags;

    protected override void Render()
    {
        using (Column(id: "outer").Pad(16).Gap(8)
            .OnKey(Keys.F5, RunCommand(Refresh))
            .OnKey(Keys.F6, MoveCommand(3, -1))
            .OnKey(Keys.F7, TagCommand(Tagged, 2)))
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

    [Command]
    private void Move(int card, int by) => Moved += card * by;

    [Command]
    private void Tag(string word, int times) => Tags += word.Length * times;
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

    // A render binding its keys makes its commands, two-value ones among them, and keeps the bindings in a pool:
    // once the pool has grown, pressing bound keys, each running a command and rendering again, allocates nothing.
    [Test, NotInParallel] // allocation counters, in a no-GC region
    public async Task BoundKeysAndTwoValueCommandsAllocateNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new KeyBindingApp { Replying = false };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 160, Fonts = fonts });
        host.Settle();
        host.Key(Keys.Tab);
        host.Settle();
        void Round()
        {
            host.Key(Keys.F6);
            host.Key(Keys.F7);
            host.Key(Keys.F5);
            host.Settle();
        }

        for (int i = 0; i < 10; i++)
        {
            Round();
        }

        app.Ran.Capacity = 64;
        long bytes;
        using (NoGc.Region())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10; i++)
            {
                Round();
            }

            bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        await Assert.That(app.Moved).IsEqualTo(-60);
        await Assert.That(app.Tags).IsEqualTo(240);
        await Assert.That(app.Ran.Count).IsEqualTo(20);
        await Allocations.AssertNone(bytes);
    }
}
