using System.Numerics;
using GpuCs.Hosting;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// A page in the app's language: the Gallery's Strings keys and phrases written into the render's text, in French
// once the language is set, in every window, with nothing allocated a frame. The language is the process's, so each
// test runs alone and puts English back.
[NotInParallel]
public class LanguageTests
{
    [Test]
    public async Task KeysAndPhrasesShowTheLanguageSet()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set("en");
        var app = new TranslatedApp();
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();
        await Assert.That(host.Find("Settings", Role.Text)).IsNotNull();
        await Assert.That(host.Find("1 new message", Role.Text)).IsNotNull();
        await Assert.That(host.Find("Discard, 3 new messages", Role.Button)).IsNotNull();
        await Assert.That(host.Find("2 new messages · Chat", Role.Text)).IsNotNull();

        host.Click("Discard, 3 new messages", Role.Button); // it sets the language: the page renders again in it
        await Assert.That(app.Language).IsEqualTo("fr");
        await Assert.That(host.Find("Réglages", Role.Text)).IsNotNull();
        await Assert.That(host.Find("1 nouveau message", Role.Text)).IsNotNull();
        await Assert.That(host.Find("Annuler, 3 nouveaux messages", Role.Button)).IsNotNull();
        await Assert.That(host.Find("2 nouveaux messages · Chat", Role.Text)).IsNotNull();
        AppLanguage.Set("en");
    }

    [Test]
    public async Task EveryWindowRendersInTheNewLanguage()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set("en");
        var app = new TranslatedApp { OpensWindow = true };
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();
        host.Click("Discard, 3 new messages", Role.Button); // opens a second window, whose button sets French
        HeadlessHost second = host.Activate("Second");
        await Assert.That(second.Find("Save changes", Role.Button)).IsNotNull();
        second.Click("Save changes", Role.Button);
        host.Settle();
        await Assert.That(second.Find("Enregistrer", Role.Button)).IsNotNull();
        await Assert.That(host.Find("Réglages", Role.Text)).IsNotNull(); // the first window, which ran no command
        AppLanguage.Set("en");
    }

    [Test]
    public async Task TheScriptsLangSetsAndSaysTheLanguage()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set("en");
        using HeadlessHost host = CommandTests.Open(new TranslatedApp(), fonts);
        host.Settle();
        var output = new StringWriter();
        int code = HeadlessScript.Execute(
            host, new StringReader("lang\nlang fr-CA\nexpect \"Réglages\" text present\nlang\nlang en\n"), output,
            interactive: false);
        string said = output.ToString();
        await Assert.That(code).IsEqualTo(0).Because(said);
        await Assert.That(said).Contains("lang=en; ships en (English), fr (Français)");
        await Assert.That(said).Contains("lang=fr-CA; ships");
        await Assert.That(host.Find("Settings", Role.Text)).IsNotNull();
    }

    [Test, NotInParallel] // allocation counters, in a no-GC region
    public async Task APageOfPhrasesAllocatesNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set("fr");
        var app = new TranslatedApp { CountsUp = true };
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();
        SemanticNode discard = host.Find("Annuler, 3 nouveaux messages", Role.Button);
        var centre = new Vector2(
            discard.Bounds.X + (discard.Bounds.Width / 2), discard.Bounds.Y + (discard.Bounds.Height / 2));
        void Round()
        {
            host.Click(centre.X, centre.Y);
            host.Settle();
        }

        for (int i = 0; i < 10; i++)
        {
            Round();
        }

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

        await Assert.That(host.Find("1 nouveau message", Role.Text)).IsNotNull();
        AppLanguage.Set("en");
        await Allocations.AssertNone(bytes);
    }
}

// Keys and phrases of the Gallery's Strings in each kind of call: a text, a button with a name, a phrase in a
// sentence of the page's. Its button sets French, opens a second window, or counts the messages up.
internal sealed partial class TranslatedApp : App
{
    public bool OpensWindow;
    public bool CountsUp;
    private int _messages = 1;

    public new string Language => base.Language;

    protected override void Render()
    {
        Root.Pad(16).Gap(8);
        Text(Strings.SettingsTitle);
        Text(Strings.NewMessages(_messages));
        Text($"{Strings.NewMessages(2)} · Chat");
        Button(Strings.Discard, DiscardCommand).Label($"{Strings.Discard}, {Strings.NewMessages(3)}");
    }

    [Command]
    private void Discard()
    {
        if (CountsUp)
        {
            _messages = 3 - _messages; // 1 and 2 in turn: each text shaped once, then steady
        }
        else if (OpensWindow)
        {
            OpenWindow(new SecondWindow(), new WindowOptions { Title = "Second", Width = 300, Height = 200 });
        }
        else
        {
            base.Language = "fr";
        }
    }
}

internal sealed partial class SecondWindow : App
{
    protected override void Render() => Button(Strings.SaveChanges, SaveCommand);

    [Command]
    private void Save() => Language = "fr";
}
