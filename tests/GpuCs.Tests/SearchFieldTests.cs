using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public class SearchFieldTests
{
    [Test]
    public async Task AFieldWithItsOwnKeysClearsOnEscapeAndThenCanLeave()
    {
        // A search field: Escape clears it first, and on an empty field the app leaves it. A field without OnKey
        // still leaves on the first Escape.
        var search = new TextEditor();
        var plain = new TextEditor();
        var keys = new KeyState();
        SceneApp? app = null;
        app = new SceneApp(ui =>
        {
            ui.TextField(search, "Search").Key("search").Width(200).OnKey(keys, Msg.Toggle);
            ui.TextField(plain, "Plain").Key("plain").Width(200);
        }, m =>
        {
            if (m != Msg.Toggle || !keys.Is(Keys.Escape)) { keys.Handled = false; return; }
            if (search.Text.Length > 0) search.SetText("");
            else app!.Tree.Focus(-1, 0);
        });
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 120, Fonts = fonts });
        host.Settle();
        app.Tree.FocusKeyed("search", 0);
        host.Type("abc");
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(search.Text.Length).IsEqualTo(0);
        await Assert.That(app.Tree.FocusedEditor).IsSameReferenceAs(search);
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(app.Tree.FocusedEditor).IsNull();

        app.Tree.FocusKeyed("plain", 0);
        host.Type("xyz");
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(plain.Text.ToString()).IsEqualTo("xyz");
        await Assert.That(app.Tree.FocusedEditor).IsNull();
    }
}
