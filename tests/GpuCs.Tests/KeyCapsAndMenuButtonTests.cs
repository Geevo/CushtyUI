using GpuCs.Desktop;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// A chat app's agent and model pickers are text buttons with a chevron that open a menu above, built by hand; its
// menus draw a keycap a key and a filled triangle for a submenu, and its tooltips name a button's keys.
public class KeyCapsAndMenuButtonTests
{
    private static readonly VectorPath Triangle = VectorPath.Parse("M8 5l10 7-10 7z");

    private sealed class PickerApp : ComponentApp<Msg>
    {
        public bool Open;
        public int Saves;

        protected override void Render()
        {
            Root.Pad(20).Gap(12);
            Button("Save", Msg.Remove).Tooltip("Save the file").Shortcut(Keys.S, KeyModifiers.Ctrl);
            Spacer();
            using (MenuButton("Build", Open, Msg.Toggle))
            {
                if (Open)
                {
                    using (Menu(PopupPlacement.Above).OnDismiss(Msg.Toggle))
                    {
                        MenuItem("Save", Msg.Remove, new KeyChord(Keys.S, KeyModifiers.Ctrl));
                        using (SubMenu("More", false, Msg.None))
                        {
                        }
                    }
                }
            }
        }

        protected override void Update(UiContext ui, Msg message)
        {
            switch (message)
            {
                case Msg.Toggle:
                    Open = !Open;
                    break;
                case Msg.Remove:
                    Saves++;
                    break;
            }
        }
    }

    [Test]
    public async Task AMenuButtonOpensItsMenuAndKeysAreCapsInMenusAndTooltips()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PickerApp { Theme = Theme.Light with { KeyCaps = true, SubMenuMark = Triangle } };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        SemanticNode button = host.Find("Build", Role.Button);
        await Assert.That(button.Is(SemanticState.Expanded)).IsFalse();
        await Assert.That(button.Bounds.Width).IsLessThan(100f);

        host.Click("Build", Role.Button);
        host.Settle();
        RectF menu = host.Semantics().First(node => node.Role == Role.Menu).Bounds;
        await Assert.That(host.Find("Build", Role.Button).Is(SemanticState.Expanded)).IsTrue();
        await Assert.That(menu.Bottom).IsLessThanOrEqualTo(button.Bounds.Y);
        string tree = host.ElementDump(parts: true);
        await Assert.That(tree).Contains("Text \"Ctrl\"");
        await Assert.That(tree).DoesNotContain("Ctrl+S");
        await Assert.That(tree).DoesNotContain("›");

        host.Key(Keys.Escape);
        host.Settle();
        RectF save = host.Find("Save", Role.Button).Bounds;
        host.PointerMove(save.X + 10, save.Y + 10);
        host.Advance(1);
        await Assert.That(host.Find("Save the file", Role.Tooltip)).IsNotNull();
        await Assert.That(host.ElementDump(parts: true)).Contains("Text \"Ctrl\"");
    }
}
