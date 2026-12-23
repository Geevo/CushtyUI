using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// Fields in a pane that binds Escape, on a page with an undo of its own.
internal sealed partial class PaneApp : App
{
    public readonly TextEditor Plain = new("typed");
    public readonly TextEditor NoUndo = new("typed") { KeepsUndo = false };
    public readonly TextEditor Password = new("typed");
    public readonly TextEditor Search = new("typed");
    public readonly ComboState Wood = new();
    public readonly ComboState Loose = new();
    public readonly string[] Trees = ["Ash", "Oak"];
    public bool Asking;
    public int Closed, Undone, Dismissed, Told;

    protected override void Render()
    {
        using (Column(id: "pane").Pad(16).Gap(8).OnKey(Keys.Escape, CloseCommand))
        {
            TextField(Plain, id: "plain", label: "Plain");
            TextField(NoUndo, id: "noundo", label: "No undo");
            PasswordField(Password, id: "password", label: "Password");
            SearchField(Search, "Find", id: "search", label: "Search");
            ComboBox(Wood, Trees, NothingCommand, id: "tree", label: "Tree");
        }

        ComboBox(Loose, Trees, NothingCommand, id: "loose", label: "Loose");
        Shortcut(Keys.Z, KeyModifiers.Ctrl, UndoCommand);
        if (Asking)
        {
            using (Dialog().OnDismiss(DismissCommand).Label("Ask"))
            {
                ComboBox(Loose, Trees, NothingCommand, id: "asked", label: "Asked");
            }
        }
    }

    [Command]
    private void Close() => Closed++;

    [Command]
    private void Undo() => Undone++;

    [Command]
    private void Dismiss()
    {
        Dismissed++;
        Asking = false;
    }

    [Command]
    private void Nothing() => Told++;
}

public class KeysOfWhatHoldsAFieldTests
{
    private static HeadlessHost Open(PaneApp app, FontLibrary fonts)
    {
        app.Wood.SetValue("Oak");
        app.Loose.SetValue("Oak");
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        return host;
    }

    private static void Press(HeadlessHost host, string field, int key, KeyModifiers modifiers = KeyModifiers.None)
    {
        host.Focus(field, field == "Password" ? Role.PasswordText : Role.TextField);
        host.Key(key, modifiers);
        host.Settle();
    }

    [Test]
    public async Task EscapeInAFieldRunsTheCommandOfThePaneItIsIn()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PaneApp();
        using HeadlessHost host = Open(app, fonts);
        Press(host, "Plain", Keys.Escape);
        await Assert.That(app.Closed).IsEqualTo(1);
        await Assert.That(app.Plain.Text.ToString()).IsEqualTo("typed");

        // A search field clears first, then it's the pane's.
        app.Closed = 0;
        host.Focus("Search");
        host.Key(Keys.Escape);
        await Assert.That((app.Search.Text.ToString(), app.Closed)).IsEqualTo(("", 0));
        host.Key(Keys.Escape);
        await Assert.That(app.Closed).IsEqualTo(1);
    }

    [Test]
    public async Task EscapeInAComboBoxKeepsItsTextWhenItMeansSomethingAroundIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PaneApp();
        using HeadlessHost host = Open(app, fonts);
        Press(host, "Tree", Keys.Escape);
        await Assert.That((app.Wood.Editor.Text.ToString(), app.Closed)).IsEqualTo(("Oak", 1));

        app.Asking = true;
        app.Invalidate();
        host.Settle();
        Press(host, "Asked", Keys.Escape);
        await Assert.That((app.Loose.Editor.Text.ToString(), app.Dismissed)).IsEqualTo(("Oak", 1));

        // With nothing else to do, it empties the text.
        Press(host, "Loose", Keys.Escape);
        await Assert.That((app.Loose.Editor.Text.ToString(), app.Closed)).IsEqualTo(("", 1));
    }

    [Test]
    public async Task UndoIsThePagesInAFieldThatKeepsNone()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PaneApp();
        using HeadlessHost host = Open(app, fonts);
        Press(host, "No undo", Keys.Z, KeyModifiers.Ctrl);
        await Assert.That(app.Undone).IsEqualTo(1);
        host.Focus("Plain", Role.TextField);
        host.Type("x");
        host.Key(Keys.Z, KeyModifiers.Ctrl);
        await Assert.That(app.Undone).IsEqualTo(1).Because("this one has an undo of its own");
        Press(host, "Password", Keys.Z, KeyModifiers.Ctrl);
        await Assert.That(app.Undone).IsEqualTo(1).Because("a typing slip in a password undoes nothing elsewhere");
    }

    private sealed class TabsApp : App<int>
    {
        protected override void Render()
        {
            using (Tabs(id: "tabs"))
            {
                Tab("Stock", true, 1, count: 12);
                Tab("Orders", false, 2);
            }
        }

        protected override void Update(UiContext ctx, int message)
        {
        }
    }

    [Test]
    public async Task ATabsCountIsBesideItsName()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new TabsApp(), new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        host.Settle();
        RectF counted = host.Find("Stock", Role.Tab).Bounds;
        RectF plain = host.Find("Orders", Role.Tab).Bounds;
        await Assert.That(counted.Height).IsEqualTo(plain.Height);
    }
}
