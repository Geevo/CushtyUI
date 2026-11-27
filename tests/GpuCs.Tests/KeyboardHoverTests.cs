using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// A key moving the focus in a menu or a list clears the hover of what the pointer rests on until the pointer moves:
/// one item lit, the one Enter takes.
/// </summary>
public class KeyboardHoverTests
{
    private enum Act { Toggle, Pick }

    private sealed class MenuApp : UiApp<Act>
    {
        public bool MenuOpen;

        protected override void Render(Ui<Act> ui)
        {
            ui.Root.Padding(16).Gap(8).AlignItems(Align.Start);
            using (ui.Button(Act.Toggle, "Font", key: 1).Begin())
            {
                if (MenuOpen)
                {
                    using (ui.Menu(key: "menu", onDismiss: Act.Toggle))
                    {
                        ui.MenuItem(Act.Pick, "Sans", key: 1);
                        ui.MenuItem(Act.Pick, "Serif", key: 2);
                        ui.MenuItem(Act.Pick, "Mono", key: 3);
                    }
                }
            }
        }

        protected override void Update(UiContext ui, Act message)
        {
            if (message == Act.Toggle)
            {
                MenuOpen = !MenuOpen;
            }
        }
    }

    private static bool Hovered(HeadlessHost host, string name, Role role) =>
        host.Find(name, role).Is(SemanticState.Hovered);

    [Test]
    public async Task AKeyInAMenuClearsTheHoverUntilThePointerMoves()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new MenuApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        host.Key(Keys.Tab);
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Sans");

        RectF mono = host.Find("Mono", Role.MenuItem).Bounds;
        float x = mono.X + (mono.Width / 2);
        float y = mono.Y + (mono.Height / 2);
        host.PointerMove(x, y);
        host.Settle();
        await Assert.That(Hovered(host, "Mono", Role.MenuItem)).IsTrue();

        host.Key(Keys.Down);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Serif");
        await Assert.That(Hovered(host, "Mono", Role.MenuItem)).IsFalse();

        host.PointerMove(x + 1, y);
        host.Settle();
        await Assert.That(Hovered(host, "Mono", Role.MenuItem)).IsTrue();
    }

    private sealed class FilesApp : UiApp<int>
    {
        public readonly TreeState Files = new() { RowHeight = 24 };
        public readonly TreeRow[] Rows = MakeRows();

        private static TreeRow[] MakeRows()
        {
            var rows = new TreeRow[60];
            for (int i = 0; i < rows.Length; i++)
            {
                rows[i] = new TreeRow(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"File {i}"));
            }

            return rows;
        }

        protected override void Render(Ui<int> ui)
        {
            ui.Root.Fill(ui.Theme.Background);
            ui.TreeView(Files, Rows, Rows.Length, 1, key: 1, label: "Files");
        }

        protected override void Update(UiContext ui, int message)
        {
        }
    }

    private static int LitRows(HeadlessHost host)
    {
        int lit = 0;
        foreach (SemanticNode node in host.Semantics())
        {
            if (node.Role == Role.TreeItem && node.Is(SemanticState.Hovered))
            {
                lit++;
            }
        }

        return lit;
    }

    // Scrolled by the key under a still pointer, the row now under it doesn't light either.
    [Test]
    public async Task AKeyInAListClearsTheHoverEvenAsItScrolls()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FilesApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts });
        host.Settle();
        host.Click("File 0", Role.TreeItem);
        host.Settle();
        RectF third = host.Find("File 3", Role.TreeItem).Bounds;
        float x = third.X + (third.Width / 2);
        float y = third.Y + (third.Height / 2);
        host.PointerMove(x, y);
        host.Settle();
        await Assert.That(Hovered(host, "File 3", Role.TreeItem)).IsTrue();

        host.Key(Keys.Down);
        host.Settle();
        await Assert.That(Hovered(host, "File 3", Role.TreeItem)).IsFalse();

        host.Key(Keys.End);
        host.Settle();
        await Assert.That(LitRows(host)).IsEqualTo(0);

        host.PointerMove(x + 1, y);
        host.Settle();
        await Assert.That(LitRows(host)).IsEqualTo(1);
    }
}
