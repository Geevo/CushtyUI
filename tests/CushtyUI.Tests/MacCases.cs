using System.Diagnostics;
using System.Runtime.Versioning;
using CushtyUI.Hosting;
using CushtyUI.Platform.Cocoa;

namespace CushtyUI.Tests;

/// <summary>The apps <see cref="MacWindowTests"/> runs, each in a process of its own (<see cref="OnMainThread"/>).
/// </summary>
[SupportedOSPlatform("macos")]
internal static partial class MacCases
{
    // Not an app, but the process that asks one to quit: macOS calls the app's delegate for another's event alone.
    private const string LogOutAsker = "LogOut ";

    public static string Run(string name)
    {
        if (name.StartsWith(LogOutAsker, StringComparison.Ordinal))
        {
            return $"{MacObject.AskToLogOut(name[LogOutAsker.Length..])}";
        }

        CaseApp app = name switch
        {
            nameof(PagesApp) => new PagesApp(),
            nameof(SecondWindowApp) => new SecondWindowApp(),
            nameof(FixedWindowApp) => new FixedWindowApp(),
            nameof(TerminatedApp) => new TerminatedApp(),
            nameof(SessionEndApp) => new SessionEndApp(),
            nameof(BackgroundApp) => new BackgroundApp(),
            nameof(MinimizedApp) => new MinimizedApp(),
            nameof(FileDialogApp) => new FileDialogApp(),
            nameof(LockedApp) => new LockedApp(),
            nameof(LinkApp) => new LinkApp(),
            nameof(HiddenApp) => new HiddenApp(),
            nameof(MenuWordsApp) => new MenuWordsApp(),
            nameof(HiddenAgainApp) => new HiddenAgainApp(),
            nameof(HiddenFullScreenApp) => new HiddenFullScreenApp(),
            nameof(TrayIconApp) => new TrayIconApp(),
            nameof(OwnedWindowApp) => new OwnedWindowApp(),
            _ => throw new ArgumentException($"no case {name}"),
        };
        int exit = DesktopHost.Run(
            app, new WindowOptions { Title = name, Width = 480, Height = 320 },
            new DesktopOptions { LiveStats = false, MacMenuWords = app is MenuWordsApp menus ? menus.Word : null });
        return exit == 0 ? app.Answer() : $"exit {exit}";
    }

    internal abstract class CaseApp : App
    {
        public abstract string Answer();
    }

    // Two pages one after the other, the first shown by the app's first render.
    private sealed partial class PagesApp : CaseApp
    {
        private readonly List<string> _seen = [];
        private WebViewState? _page = Page();

        public PagesApp() => Post(OpenAndCloseCommand);

        public override string Answer() => string.Join("; ", _seen);

        protected override void Render()
        {
            if (_page != null)
            {
                WebView(_page).Width(300).Height(200);
            }

            Text("Over the page");
        }

        private static WebViewState Page()
        {
            var page = new WebViewState();
            page.ShowHtml("<p>A page</p>");
            return page;
        }

        [Command]
        private async void OpenAndClose()
        {
            for (int i = 0; i < 2; i++)
            {
                await Task.Delay(1500);
                MacObject[] watched =
                [
                    MacObject.Of("CushtyWebView"),
                    MacObject.Of("CushtyOverPages"),
                    MacObject.Of("CushtyOverPages", "layer"),
                ];
                _page!.Dispose();
                _page = null;
                Invalidate();
                await Task.Delay(1000);
                _seen.Add(string.Join(", ", watched.Select(static each => each.State)));
                _page = i == 0 ? Page() : null;
                Invalidate();
            }

            Quit();
        }
    }

    // A window opened over the main one and closed again.
    private sealed partial class SecondWindowApp : CaseApp
    {
        private string _state = "";

        public SecondWindowApp() => Post(OpenAndCloseCommand);

        public override string Answer() => _state;

        protected override void Render() => Text("Main");

        [Command]
        private async void OpenAndClose()
        {
            var second = new SecondApp();
            AppWindow window = OpenWindow(second, new WindowOptions { Title = "Second", Width = 300, Height = 200 });
            await Task.Delay(1000);
            MacObject layer = MacObject.At(window.Native.Window);
            window.Close();
            await Task.Delay(1000);
            _state = layer.State;
            Quit();
        }
    }

    // A window the person can't resize, given another size by the app.
    private sealed partial class FixedWindowApp : CaseApp
    {
        private string _seen = "";

        public FixedWindowApp() => Post(ResizeCommand);

        public override string Answer() => _seen;

        protected override void Render() => Text("Main");

        [Command]
        private async void Resize()
        {
            var options = new WindowOptions { Title = "Fixed", Width = 300, Height = 200, Resizable = false };
            AppWindow window = OpenWindow(new SecondApp(), options);
            await Task.Delay(1000);
            WindowState state = window.State;
            window.Bounds = new WindowBounds(null, null, 360, 240);
            await Task.Delay(500);
            _seen = $"{state}, {window.Bounds.Width} by {window.Bounds.Height}";
            Quit();
        }
    }

    // Asked to quit while at rest, by the run loop inside AppKit's wait, as the Dock's menu asks.
    private sealed partial class TerminatedApp : CaseApp
    {
        private const double AskAfter = 2;
        private double _asked;
        private double _heard;

        public TerminatedApp() => Post(AskCommand);

        public override string Answer() => _heard - _asked - AskAfter < 1 ? "at once" : $"{_heard - _asked:F1} s";

        protected override void Render() => Text("At rest");

        public override bool OnCloseRequested(UiContext ui, CloseReason reason)
        {
            _heard = ui.Now;
            return true;
        }

        [Command]
        private void Ask()
        {
            _asked = Now;
            MacObject.AskToQuit(AskAfter);
            _ = Task.Delay(TimeSpan.FromSeconds(8)).ContinueWith(_ => Post(GiveUpCommand), TaskScheduler.Default);
        }

        [Command]
        private void GiveUp()
        {
            _heard = double.PositiveInfinity;
            Quit();
        }
    }

    // Asked to end as macOS asks when the user logs out: kept open the first time, ended the second.
    private sealed partial class SessionEndApp : CaseApp
    {
        private readonly List<string> _seen = [];
        private int _asked;

        public SessionEndApp() => Post(LogOutCommand);

        public override string Answer() => string.Join(", ", _seen);

        protected override void Render() => Text("Unsaved changes");

        public override bool OnCloseRequested(UiContext ui, CloseReason reason)
        {
            _seen.Add($"{reason}");
            return ++_asked > 1;
        }

        [Command]
        private async void LogOut()
        {
            await Task.Delay(1000);
            string ask = $"{LogOutAsker}{Environment.ProcessId}";
            string answer = await OnMainThread.Run(ask);
            _seen.Add(answer == "-128" ? "called off" : $"answered {answer}");
            MacObject.AskToQuit(5); // heard as one more request where the app doesn't end
            _ = OnMainThread.Run(ask); // not awaited: the app ends once its commands have
        }
    }

    // Goes on in the background when its window is closed, as the reference says how, and is then asked to quit.
    private sealed partial class BackgroundApp : CaseApp
    {
        private readonly List<string> _seen = [];

        public BackgroundApp() => Post(CloseCommand);

        public override string Answer() => string.Join(", ", _seen);

        protected override void Render() => Text("In the background");

        public override bool OnCloseRequested(UiContext ui, CloseReason reason)
        {
            bool ends = reason is not (CloseReason.User or CloseReason.App);
            _seen.Add($"{reason} {(ends ? "ends" : "hides")}");
            if (!ends)
            {
                Window.Hide();
            }

            return ends;
        }

        [Command]
        private async void Close()
        {
            await Task.Delay(1000);
            Window.RequestClose();
            await Task.Delay(1000);
            MacObject.AskToQuit(0.1);
            _ = Task.Delay(TimeSpan.FromSeconds(5)).ContinueWith(_ => Post(GiveUpCommand), TaskScheduler.Default);
        }

        [Command]
        private void GiveUp()
        {
            _seen.Add("still running");
            Quit();
        }
    }

    private sealed class SecondApp : App
    {
        protected override void Render() => Text("Second");
    }

    // Woken from another thread while a file dialog is up, and then a few times at rest after it was cancelled.
    private sealed partial class FileDialogApp : CaseApp
    {
        private int _atOnce;

        public FileDialogApp() => Post(AskCommand);

        public override string Answer() => $"woken at once {_atOnce} times";

        protected override void Render() => Text("At rest");

        // The end of a delay comes from another thread. Where none is heard of, the case is ended by the last request.
        [Command]
        private async void Ask()
        {
            await Task.Delay(1000);
            MacObject.CancelDialog(1);
            _ = WakeAsync();
            await ShowFileDialog(new FileDialog { Kind = FileDialogKind.Open });
            MacObject.AskToQuit(8);
            for (int time = 0; time < 3; time++)
            {
                long asked = Stopwatch.GetTimestamp();
                await WakeAsync();
                _atOnce += Stopwatch.GetElapsedTime(asked) < TimeSpan.FromSeconds(1) ? 1 : 0;
            }

            Quit();
        }

        private static async Task WakeAsync() => await Task.Delay(500);
    }

    // A spinner, and whether it's drawn each time it's counted.
    private abstract class SpinnerApp : CaseApp
    {
        private readonly List<string> _drawn = [];

        public sealed override string Answer() => string.Join(", ", _drawn);

        protected override void Render() => Spinner(label: "Working");

        protected void Note(string seen) => _drawn.Add(seen);

        protected async Task Count()
        {
            long before = Context.PresentedFrame;
            await Task.Delay(1000);
            _drawn.Add(Context.PresentedFrame - before > 10 ? "drawn" : "still");
        }
    }

    // At rest, and handed a link as AppKit hands one over.
    private sealed partial class LinkApp : CaseApp
    {
        private const string Link = "notes://open?page=A%20page&text=longer-than-the-64-characters-one-event-carries";
        private string _opened = "none";

        public LinkApp() => Post(OpenCommand);

        public override string Answer() => _opened == Link ? "whole" : _opened;

        protected override void Render() => Text("At rest");

        public override void OnOpenRequested(UiContext ui, string address) => _opened = address;

        [Command]
        private async void Open()
        {
            await Task.Delay(1000);
            MacObject.OpenLink(Link);
            await Task.Delay(1000);
            Quit();
        }
    }

    // On screen, behind the lock screen and on screen again.
    private sealed partial class LockedApp : SpinnerApp
    {
        public LockedApp() => Post(LockCommand);

        [Command]
        private async void Lock()
        {
            await Task.Delay(1500);
            await Count();
            MacObject.TellLocked(true);
            await Task.Delay(1000);
            await Count();
            MacObject.TellLocked(false);
            await Task.Delay(1000);
            await Count();
            Quit();
        }
    }

    // Has an Edit menu of its own and words for the system's menus, in Turkish.
    private sealed partial class MenuWordsApp : CaseApp
    {
        private string _menus = "";

        public MenuWordsApp() => Post(ReadCommand);

        public string? Word(string english) => english switch
        {
            "Quit {app}" => "{app} Uygulamasından Çık",
            "Edit" => "Düzen",
            "Window" => "Pencere",
            _ => null,
        };

        public override string Answer() => _menus;

        protected override void Render()
        {
            using (MenuBar())
            {
                using (MenuTitle("Düzen", false, ReadCommand))
                {
                }
            }
        }

        [Command]
        private async void Read()
        {
            await Task.Delay(1000);
            _menus = MacObject.Menus().Replace(CocoaApp.AppName, "App", StringComparison.Ordinal);
            Quit();
        }
    }

    // On screen with a dialog over it, hidden, and brought back by a click on the Dock's icon. Glass and a faded group
    // each need textures as large as the window.
    private sealed partial class HiddenApp : SpinnerApp
    {
        private const int Width = 900, Height = 600;

        public HiddenApp() => Post(HideCommand);

        protected override void Render()
        {
            base.Render();
            using (Row().Gap(12).Opacity(0.6f))
            {
                Box().Width(200).Height(200).Fill(Colors.Accent);
                Box().Width(200).Height(200).Fill(Colors.Accent);
            }

            using (Card().Glass())
            {
                Text("Over it");
            }
        }

        [Command]
        private async void Hide()
        {
            var over = new WindowOptions { Title = "Second", Width = 300, Height = 200 };
            AppWindow dialog = OpenWindow(new SecondApp(), over);
            Window.Bounds = new WindowBounds(null, null, Width, Height);
            await Task.Delay(1500);
            await Count();
            long textures = MacObject.GpuBytes();
            (long drawables, string held) = await MacMemory.DrawableBytes();
            Window.Hide();
            await Task.Delay(1500);
            await Count();

            // The page's own texture, and every one of the layer's drawables, of which it has two at least.
            float page = Width * Height * Window.Scale * Window.Scale * 4;
            long texturesGone = textures - MacObject.GpuBytes();
            (long drawablesLeft, string left) = await MacMemory.DrawableBytes();
            bool givenBack = texturesGone > page && drawables >= page * 2 && drawablesLeft < page;
            string kept = $"textures {textures} less {texturesGone}, drawables {drawables} then {drawablesLeft}: "
                + $"{held} then {left}";
            Note(givenBack ? "given back" : kept);
            Note(Window.IsVisible || dialog.IsVisible ? "seen" : "unseen");
            MacObject.ClickDockIcon();
            await Task.Delay(1500);
            await Count();
            Note(Window.IsVisible && dialog.IsVisible ? "seen" : "unseen");
            Quit();
        }
    }

    // Hidden three times over, and what its layer's drawables hold each time.
    private sealed partial class HiddenAgainApp : SpinnerApp
    {
        private const int Width = 900, Height = 600;

        public HiddenAgainApp() => Post(HideCommand);

        [Command]
        private async void Hide()
        {
            Window.Bounds = new WindowBounds(null, null, Width, Height);
            float page = Width * Height * Window.Scale * Window.Scale * 4;
            for (int time = 0; time < 3; time++)
            {
                await Task.Delay(1200);
                Window.Hide();
                await Task.Delay(500);
                (long left, string held) = await MacMemory.DrawableBytes();
                Note(left < page ? "given back" : held);
                Window.Show();
            }

            Quit();
        }
    }

    // Hidden while full screen: out of the space it had, and back in one as it's shown.
    private sealed partial class HiddenFullScreenApp : SpinnerApp
    {
        public HiddenFullScreenApp() => Post(HideCommand);

        [Command]
        private async void Hide()
        {
            const int Animation = 3000;
            await Task.Delay(1000);
            Window.State = WindowState.FullScreen;
            await Task.Delay(Animation);
            Note($"{Window.State}");
            Window.Hide();
            await Task.Delay(Animation);
            await Count();
            Note(Window.IsVisible ? "seen" : "unseen");
            Window.Show();
            await Task.Delay(Animation);
            await Count();
            Note($"{Window.State}");
            Quit();
        }
    }

    // A window that opens hidden over the main one, then shown, hidden and shown again.
    private sealed partial class OwnedWindowApp : CaseApp
    {
        private readonly List<string> _seen = [];

        public OwnedWindowApp() => Post(OpenHiddenCommand);

        public override string Answer() => string.Join(", ", _seen);

        protected override void Render() => Text("Main");

        [Command]
        private async void OpenHidden()
        {
            const string Title = "Owned";
            var options = new WindowOptions { Title = Title, Width = 300, Height = 200, Visible = false };
            AppWindow window = OpenWindow(new SecondApp(), options);
            await Task.Delay(1000);
            _seen.Add(MacObject.Place(Title));
            window.Show();
            await Task.Delay(1000);
            _seen.Add(MacObject.Place(Title));
            window.Hide();
            await Task.Delay(1000);
            _seen.Add(MacObject.Place(Title));
            window.Show();
            await Task.Delay(1000);
            _seen.Add(MacObject.Place(Title));
            Quit();
        }
    }

    // On screen, in the Dock and on screen again.
    private sealed partial class MinimizedApp : SpinnerApp
    {
        public MinimizedApp() => Post(MinimizeCommand);

        [Command]
        private async void Minimize()
        {
            await Task.Delay(1500);
            await Count();
            Window.Minimize();
            await Task.Delay(2000);
            MacObject.TellScreenChanged(); // as AppKit does on some Macs as a window goes in the Dock
            await Count();
            Window.State = WindowState.Normal;
            await Task.Delay(1500);
            await Count();
            Quit();
        }
    }
}
