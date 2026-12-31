using CushtyUI.Imaging;
using CushtyUI.Platform.Cocoa;

namespace CushtyUI.Tests;

internal static partial class MacCases
{
    // Its window hidden, an icon in the menu bar: how it looks there, a click on it, its menu and an item of that, the
    // page's data changing it, and the page no longer describing it.
    private sealed partial class TrayIconApp : CaseApp
    {
        private static readonly VectorPath Square = VectorPath.Parse("M4 4h16v16H4z");

        private readonly List<string> _seen = [];
        private bool _described = true, _sound, _sizesOpen;

        public TrayIconApp() => Post(UseCommand);

        public override string Answer() => string.Join("; ", _seen);

        protected override void Render()
        {
            if (!_described)
            {
                return;
            }

            using (TrayIcon(Square, _sound ? "Clips, sound on" : "Clips", ShowCommand))
            {
                MenuHeading("Clips");
                MenuCheck("Sound", _sound, SoundCommand);
                using (SubMenu("Size", _sizesOpen, SizesCommand))
                {
                    if (_sizesOpen)
                    {
                        using (Menu(PopupPlacement.End).OnDismiss(SizesCommand))
                        {
                            MenuItem("Small", SoundCommand);
                        }
                    }
                }

                MenuSeparator();
                MenuItem("Quit", SoundCommand);
            }
        }

        [Command]
        private void Show()
        {
            _seen.Add("clicked");
            Window.Show();
        }

        [Command]
        private void Sound() => _sound = !_sound;

        [Command]
        private void Sizes() => _sizesOpen = !_sizesOpen;

        [Command]
        private async void Use()
        {
            Window.Hide();
            await Task.Delay(1000);
            (nint button, nint menu) = CocoaTrayIcon.Shown.Single().Native;
            nint image = Objc.Send(button, Objc.Sel("image"));
            bool template = Objc.SendBool(image, Objc.Sel("isTemplate"));
            NSSize size = Objc.SendSize(image, Objc.Sel("size"));
            _seen.Add($"{NameOf(button)}, {(template ? "template" : "picture")} {size.Width}x{size.Height}");

            Objc.Call(button, Objc.Sel("performClick:"), 0);
            await Task.Delay(500);
            _seen.Add(Window.IsVisible ? "shown" : "hidden");

            _seen.Add(Lines(menu));
            Objc.Call(menu, Objc.Sel("performActionForItemAtIndex:"), 1);
            await Task.Delay(500);
            _seen.Add(NameOf(button));

            _described = false;
            Invalidate();
            await Task.Delay(500);
            _seen.Add(CocoaTrayIcon.Shown.Count == 0 ? "gone" : "still there");
            Quit();
        }

        private static string NameOf(nint button) => Objc.Text(Objc.Send(button, Objc.Sel("toolTip")));

        // The menu's lines once its delegate has been told, as the system tells it, that the menu is about to open.
        private static string Lines(nint menu)
        {
            Objc.Call(Objc.Send(menu, Objc.Sel("delegate")), Objc.Sel("menuNeedsUpdate:"), menu);
            List<string> lines = [];
            for (nint index = 0; index < Objc.Send(menu, Objc.Sel("numberOfItems")); index++)
            {
                nint item = Objc.Send(menu, Objc.Sel("itemAtIndex:"), index);
                if (Objc.SendBool(item, Objc.Sel("isSeparatorItem")))
                {
                    lines.Add("-");
                    continue;
                }

                string line = Objc.Text(Objc.Send(item, Objc.Sel("title")));
                line += Objc.SendBool(item, Objc.Sel("isEnabled")) ? "" : " off";
                nint inside = Objc.Send(item, Objc.Sel("submenu"));
                lines.Add(line + (inside == 0 ? "" : $" ({Lines(inside)})"));
            }

            return string.Join(", ", lines);
        }
    }
}
