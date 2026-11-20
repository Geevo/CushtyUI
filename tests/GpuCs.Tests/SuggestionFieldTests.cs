using GpuCs.Desktop;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// What porting a chat app's composer (screen 3) found missing: a message box that offers commands and
/// files as it's typed in, moving through them with the arrows and picking with Enter or Tab, while the box itself
/// is many lines long.
/// </summary>
public class SuggestionFieldTests
{
    internal sealed class ComposerApp : UiApp<PickMsg>
    {
        public readonly TextEditor Prompt = new() { Multiline = true };
        public readonly KeyState Pressed = new();
        public readonly List<int> Seen = [];

        protected override void Render(Ui<PickMsg> ui)
        {
            using (ui.Column(key: 1, padding: 20, gap: 8))
            {
                ui.TextField(Prompt, "Message", key: 1, width: 300).OnKey(Pressed, new PickMsg(0));
                ui.Button(new PickMsg(1), "After", key: 2);
            }
        }

        protected override void Update(UiContext ui, PickMsg message) => Seen.Add(Pressed.Key);
    }

    [Test]
    public async Task AFieldOfferingSuggestionsGivesItsArrowsEnterAndTabToTheApp()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ComposerApp();
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        host.Focus("Message", Role.TextField);
        host.Type("one\ntwo\n/");
        int caret = app.Prompt.Caret;

        // Not suggesting: Up moves the caret a line, Tab leaves the field.
        host.Key(Keys.Up);
        await Assert.That(app.Prompt.Caret).IsNotEqualTo(caret);
        app.Prompt.MoveTo(caret);

        app.Prompt.Suggesting = true;
        app.Seen.Clear();
        host.Key(Keys.Up);
        host.Key(Keys.Down);
        host.Key(Keys.Tab);
        host.Key(Keys.Enter);
        await Assert.That(app.Prompt.Caret).IsEqualTo(caret);
        await Assert.That(app.Prompt.Text.ToString()).IsEqualTo("one\ntwo\n/");
        await Assert.That(string.Join(",", app.Seen)).IsEqualTo($"{Keys.Up},{Keys.Down},{Keys.Tab},{Keys.Enter}");
        await Assert.That(Focused(host)).IsTrue();

        // The list closed: Tab leaves the field again.
        app.Prompt.Suggesting = false;
        host.Key(Keys.Tab);
        await Assert.That(Focused(host)).IsFalse();
    }

    internal sealed class RingApp : UiApp<PickMsg>
    {
        public readonly TextEditor Ringed = new();
        public readonly TextEditor Plain = new();

        protected override void Render(Ui<PickMsg> ui)
        {
            using (ui.Column(key: 1, padding: 20, gap: 20))
            {
                ui.TextField(Ringed, "Ringed", key: 1, width: 300);
                ui.TextField(Plain, "Message", key: 2, width: 300, focusRing: false);
            }
        }

        protected override void Update(UiContext ui, PickMsg message)
        {
        }
    }

    [Test]
    public async Task AFieldWithoutAFocusRingKeepsItsOwnBorderWhenFocused()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RingApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        host.Settle();

        host.Focus("Ringed", Role.TextField);
        host.Settle();
        await Assert.That(Blue(host, "Ringed")).IsTrue();

        host.Focus("Message", Role.TextField);
        host.Settle();
        await Assert.That(Focused(host)).IsTrue();
        await Assert.That(Blue(host, "Message")).IsFalse();
    }

    // The middle of the field's left edge is the focus ring's blue.
    private static bool Blue(HeadlessHost host, string name)
    {
        RectF field = host.Find(name, Role.TextField).Bounds;
        Span<byte> pixel = host.Capture().Pixel((int)field.X, (int)(field.Y + field.Height / 2));
        return pixel[2] > pixel[0] + 80;
    }

    private static bool Focused(HeadlessHost host) => host.Find("Message", Role.TextField).Is(SemanticState.Focused);
}
