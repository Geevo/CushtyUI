using CushtyUI.Hosting;
using CushtyUI.Platform;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// A search field as a page writes one: its layout, name, OnChange and keys on the one call.
internal sealed partial class SearchFieldApp : App
{
    public readonly TextEditor Search = new();
    public readonly TextEditor Other = new();
    public int Changes, Downs;
    public bool BindEscape;

    protected override void Render()
    {
        Root.Pad(16).Gap(8);
        Command? escape = BindEscape ? MovedCommand : null;
        SearchField(Search, "Search mail", label: "Search mail")
            .Width(240)
            .OnChange(ChangedCommand)
            .OnKey(Keys.Down, MovedCommand)
            .OnKey(Keys.Escape, escape);
        TextField(Other, "Other", label: "Other");
    }

    [Command]
    private void Changed() => Changes++;

    [Command]
    private void Moved() => Downs++;
}

public class SearchFieldTests
{
    // The box is what the page lays out and names, and the text inside takes the name, the focus and the edits; Down
    // bound on the box is the page's, not the caret's; Escape clears what's typed, an edit OnChange hears, then
    // leaves the field, unless the page binds Escape itself.
    [Test]
    public async Task ASearchFieldClearsOnEscapeAndItsBoxTakesTheFieldsSettings()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SearchFieldApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        host.Settle();
        await Assert.That(host.Check().Count).IsEqualTo(0).Because(string.Join("\n", host.Check()));

        SemanticNode field = host.Find("Search mail", Role.TextField);
        await Assert.That(field.Bounds.Width is > 180 and < 240).IsTrue()
            .Because($"the box is 240 wide and the text sits after the icon in it, {field.Bounds.Width} wide");
        host.Click("Search mail", Role.TextField);
        host.Type("invoice");
        host.Settle();
        await Assert.That(app.Changes).IsEqualTo(1).Because("the box's OnChange is the text's");

        host.Key(Keys.Down);
        host.Settle();
        await Assert.That(app.Downs).IsEqualTo(1);

        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(app.Search.Text.ToString()).IsEqualTo("");
        await Assert.That(app.Changes).IsEqualTo(2).Because("clearing is an edit the page hears");
        await Assert.That(host.Find("Search mail", Role.TextField).Is(SemanticState.Focused)).IsTrue();

        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(host.Find("Search mail", Role.TextField).Is(SemanticState.Focused)).IsFalse()
            .Because("with nothing to clear, Escape leaves the field");

        app.BindEscape = true;
        app.Invalidate();
        host.Click("Search mail", Role.TextField);
        host.Type("x");
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(app.Downs).IsEqualTo(2).Because("a page binding Escape on the box gets it");
        await Assert.That(app.Search.Text.ToString()).IsEqualTo("x");
    }

    // Dictation and form fillers set a field through the screen reader's interface, with no key pressed: a search
    // that filters as it's typed has to filter then too.
    [Test]
    public async Task TextAScreenReaderSetsIsHeardAsTypingIs()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SearchFieldApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        host.Settle();
        var actions = (ISemanticActions)app;
        int field = host.Find("Search mail", Role.TextField).VisualId;

        await Assert.That(actions.SetText(field, "invoice")).IsTrue();
        await Assert.That(app.Search.Value).IsEqualTo("invoice");
        await Assert.That(app.Changes).IsEqualTo(1).Because("the whole text was set, with the focus elsewhere");

        await Assert.That(actions.ReplaceText(field, 0, 2, "")).IsTrue();
        await Assert.That(app.Search.Value).IsEqualTo("voice");
        await Assert.That(app.Changes).IsEqualTo(2).Because("part of it was taken out");

        await Assert.That(actions.ReplaceText(field, 1, 1, "")).IsTrue();
        await Assert.That(app.Changes).IsEqualTo(2).Because("nothing changed");

        await Assert.That(actions.SetText(field, "")).IsTrue();
        await Assert.That(app.Search.Value).IsEqualTo("");
        await Assert.That(app.Changes).IsEqualTo(3).Because("it was emptied");
    }
}
