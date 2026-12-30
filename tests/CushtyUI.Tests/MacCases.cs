using System.Runtime.Versioning;
using CushtyUI.Hosting;

namespace CushtyUI.Tests;

/// <summary>The apps <see cref="MacWindowTests"/> runs, each in a process of its own (<see cref="OnMainThread"/>).
/// </summary>
[SupportedOSPlatform("macos")]
internal static partial class MacCases
{
    public static string Run(string name)
    {
        CaseApp app = name switch
        {
            nameof(TerminatedApp) => new TerminatedApp(),
            _ => throw new ArgumentException($"no case {name}"),
        };
        int exit = DesktopHost.Run(
            app, new WindowOptions { Title = name, Width = 480, Height = 320 },
            new DesktopOptions { LiveStats = false });
        return exit == 0 ? app.Answer() : $"exit {exit}";
    }

    internal abstract class CaseApp : App
    {
        public abstract string Answer();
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

    private sealed class SecondApp : App
    {
        protected override void Render() => Text("Second");
    }
}
