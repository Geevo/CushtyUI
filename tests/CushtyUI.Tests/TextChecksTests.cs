using CushtyUI.Hosting;
using CushtyUI.Text;

namespace CushtyUI.Tests;

/// <summary>What <c>check</c> says of text a person can't read whole: a word cut in two, or under a control.</summary>
[NotInParallel("fonts")]
public class TextChecksTests
{
    private static string Check(App app)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        return string.Join("\n", host.Check());
    }

    // "Morning" in a button a little too narrow went on two lines, "Mornin" and "g", and passed: its box had grown.
    [Test]
    [Arguments("Morning", 50f, true)]
    [Arguments("Good morning", 60f, false)] // breaks at its space
    [Arguments("Morning", 90f, false)]
    [Arguments("well-known", 50f, false)] // breaks after its hyphen
    [Arguments("9f86d081884c7d659a2feaa0c55ad015", 90f, false)] // a hash breaks anywhere
    [Arguments("おはようございます", 60f, false)] // no spaces: breaks between any two
    public async Task AWordCutInTwoIsFound(string text, float width, bool expected)
    {
        string found = Check(new NarrowTextApp(text, width));
        await Assert.That(found.Contains("split-word", StringComparison.Ordinal)).IsEqualTo(expected).Because(found);
    }

    [Test]
    public async Task ASplitWordIsNamedWithItsTwoParts()
    {
        string found = Check(new NarrowTextApp("Morning", 50));
        await Assert.That(found).Contains("\"Mornin\" and \"g\"").Because(found);
    }

    // A dial's two buttons, pinned to its foot, lay over the word under its number once the text was larger.
    [Test]
    [Arguments(0f, true)]
    [Arguments(60f, false)]
    public async Task TextUnderAButtonIsFound(float below, bool expected)
    {
        string found = Check(new ButtonOverTextApp(below, scrolls: false));
        await Assert.That(found.Contains("hidden-text", StringComparison.Ordinal)).IsEqualTo(expected).Because(found);
    }

    [Test]
    public async Task TextThatScrollsUnderAButtonIsntHidden()
    {
        string found = Check(new ButtonOverTextApp(0, scrolls: true));
        await Assert.That(found).DoesNotContain("hidden-text").Because(found);
    }

    // A name ending in … is measured whole, which reached past its box and under the button beside it.
    [Test]
    public async Task TextCutShortBesideAButtonIsntHidden()
    {
        string found = Check(new CutShortTextApp());
        await Assert.That(found).DoesNotContain("hidden-text").Because(found);
    }

    [Test]
    public async Task TextUnderAnOpenMenuIsntHidden()
    {
        string found = Check(new MenuOverTextApp());
        await Assert.That(found).DoesNotContain("hidden-text").Because(found);
    }
}

internal sealed class NarrowTextApp(string text, float width) : App
{
    protected override void Render()
    {
        Root.Pad(20).ItemsStart();
        using (Column().Width(width))
        {
            Text(text).Wrap();
        }
    }
}

internal sealed partial class ButtonOverTextApp(float below, bool scrolls) : App
{
    protected override void Render()
    {
        Root.Pad(20).ItemsStart();
        using (Column().Size(200, 120))
        {
            using (Column().FillWidth().Height(120).Scroll(scrolls ? ScrollMode.Vertical : ScrollMode.None))
            {
                Text("Heating the living room");
            }

            Button("Warmer", PickCommand).Absolute(20, below);
        }
    }

    [Command]
    private void Pick()
    {
    }
}

internal sealed partial class CutShortTextApp : App
{
    protected override void Render()
    {
        Root.Pad(20).ItemsStart();
        using (Row().Width(200).Gap(8).ItemsCenter())
        {
            Text("A name much longer than the room beside its button").Ellipsis();
            Button("Close", PickCommand);
        }
    }

    [Command]
    private void Pick()
    {
    }
}

internal sealed partial class MenuOverTextApp : App
{
    protected override void Render()
    {
        Root.Pad(20).ItemsStart();
        using (Within(Button("Sort", PickCommand)))
        {
            using (Menu().OnDismiss(PickCommand))
            {
                MenuItem("Name", PickCommand);
                MenuItem("Date", PickCommand);
            }
        }

        Text("Under the open menu");
    }

    [Command]
    private void Pick()
    {
    }
}
