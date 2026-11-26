using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// A shortcut is looked for from where the person is working, out: the focused element, or with nothing focused
/// the one the last press landed on, then each ancestor's elements in turn, along the
/// focus path. Two panes can each bind one chord, and <c>check</c> says when one of two can't be reached.
/// </summary>
public class ShortcutScopeTests
{
    private enum Pane { Left, Right }

    private sealed class PanesApp : UiApp<Pane>
    {
        public readonly List<Pane> Found = [];
        public readonly TextEditor RightField = new("");

        protected override void Render(Ui<Pane> ui)
        {
            using (ui.Row(gap: 8, padding: 8))
            {
                PaneOf(ui, Pane.Left, "Left notes");
                PaneOf(ui, Pane.Right, "Right notes");
            }
        }

        private void PaneOf(Ui<Pane> ui, Pane pane, string notes)
        {
            using (ui.Card(key: (int)pane, gap: 8, padding: 12, grow: true))
            {
                ui.Button(pane, "Find").Shortcut(Keys.F, KeyModifiers.Ctrl);
                ui.Text(notes);
                if (pane == Pane.Right)
                {
                    ui.TextField(RightField, label: "Right search");
                }
            }
        }

        protected override void Update(UiContext ui, Pane message) => Found.Add(message);
    }

    [Test]
    public async Task TwoPanesBindOneChordAndTheOneWorkedInAnswers()
    {
        var app = new PanesApp();
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 200, Fonts = fonts });
        host.Settle();

        host.Key(Keys.F, KeyModifiers.Ctrl); // nothing pressed or focused: the first in tree order
        host.Click("Right notes");
        host.Key(Keys.F, KeyModifiers.Ctrl);
        host.Click("Left notes");
        host.Key(Keys.F, KeyModifiers.Ctrl);
        host.Click("Right search", Role.TextField);
        host.Key(Keys.F, KeyModifiers.Ctrl);
        await Assert.That(string.Join(" ", app.Found)).IsEqualTo("Left Right Left Right");

        // Not a clash: each pane's own button is found first from inside it.
        await Assert.That(host.Check().Count(problem => problem.Code == "shortcut")).IsEqualTo(0);
    }

    private sealed class ClashApp : UiApp<int>
    {
        protected override void Render(Ui<int> ui)
        {
            using (ui.Row(gap: 8, padding: 8))
            {
                ui.Button(1, "Save").Shortcut(Keys.S, KeyModifiers.Ctrl);
                ui.Button(2, "Save all").Shortcut(Keys.S, KeyModifiers.Ctrl);
                ui.Button(3, "Find").Shortcut(Keys.F, KeyModifiers.Ctrl);
            }
        }

        protected override void Update(UiContext ui, int message)
        {
        }
    }

    [Test]
    public async Task CheckSaysWhenTheLaterOfTwoChordsIsReachedOnlyFromItself()
    {
        var app = new ClashApp();
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 80, Fonts = fonts });
        host.Settle();
        List<ElementProblem> clashes = [.. host.Check().Where(problem => problem.Code == "shortcut")];
        await Assert.That(clashes.Count).IsEqualTo(1);
        await Assert.That(clashes[0].Element).Contains("Save all");
        await Assert.That(clashes[0].Message).Contains("Ctrl+S").And.Contains("\"Save\"");
    }
}
