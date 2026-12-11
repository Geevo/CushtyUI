using GpuCs.Desktop;
using GpuCs.Diagnostics;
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
            using (MenuButton("High", false, Msg.None, color: Colors.MutedText, chevron: 16).PadLeft(11).PadRight(7))
            {
            }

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

    // An effort picker with a muted label, a 16 px chevron and its own padding: MenuButton drew its label in the
    // text colour and a 12 px chevron, so the port kept its own button.
    [Test]
    public async Task AMenuButtonsLabelAndChevronTakeAColourAndASize()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PickerApp { Theme = Theme.Light };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        string tree = host.ElementDump(parts: true);
        string[] high = tree[tree.IndexOf("Text \"High\"", StringComparison.Ordinal)..].Split('\n');
        await Assert.That(high[1]).Contains("Icon").And.Contains("16x16");

        // Its label is drawn muted: its darkest pixel lighter than the Build button's.
        RgbaImage image = host.Capture();
        await Assert.That(Darkest(image, host.Find("High", Role.Button).Bounds))
            .IsGreaterThan(Darkest(image, host.Find("Build", Role.Button).Bounds) + 40);
    }

    private static int Darkest(RgbaImage image, RectF box)
    {
        int darkest = 255;
        for (int y = (int)box.Y; y < (int)box.Bottom; y++)
        {
            for (int x = (int)box.X; x < (int)box.Right; x++)
            {
                darkest = Math.Min(darkest, image.Pixel(x, y)[1]);
            }
        }

        return darkest;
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
