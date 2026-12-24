using System.Runtime.InteropServices;
using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Platform.Sdl3;
using GpuCs.UI;

namespace GpuCs.Tests;

// Files and text dragged in from other apps need OLE, which needs a single-threaded apartment, and .NET's main thread
// is a multi-threaded one unless Main says otherwise (an app of top-level statements can't): SDL then falls back to the
// old WM_DROPFILES, which says nothing while the pointer is over the window and gives no position at the drop, so every
// drop landed at (0, 0). DesktopHost.Run runs the loop on an apartment thread of its own.
// DesktopHost.Run asks for the person's language, which the whole process shares: every window open renders again.
[NotInParallel]
public class WindowsLoopTests
{
    private sealed class ApartmentApp : AppBase
    {
        public ApartmentState Apartment = ApartmentState.Unknown;
        public int Starts;
        public override void OnStart(UiContext ui)
        {
            Apartment = Thread.CurrentThread.GetApartmentState();
            Starts++;
            ui.Quit();
        }
    }

    [Test]
    public async Task TheWindowsLoopRunsInASingleThreadedApartmentWhateverThreadStartsIt()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip.Test("Windows only");
            return;
        }

        var app = new ApartmentApp();
        int exit = int.MinValue;
        // This thread is a thread pool's, a multi-threaded apartment, as an app's main thread is.
        var starter = new Thread(() =>
        {
            try
            {
                var window = new WindowOptions { Title = "apartment test", Width = 320, Height = 200 };
                exit = DesktopHost.Run(app, window, new DesktopOptions { LiveStats = false });
            }
            catch (InvalidOperationException) // no window to be had here
            {
                exit = -1;
            }
        });
        starter.SetApartmentState(ApartmentState.MTA);
        starter.Start();
        await Assert.That(starter.Join(TimeSpan.FromSeconds(60))).IsTrue();
        if (exit == -1)
        {
            Skip.Test("no window");
            return;
        }

        await Assert.That(app.Starts).IsEqualTo(1);
        await Assert.That(app.Apartment).IsEqualTo(ApartmentState.STA);
        await Assert.That(exit).IsEqualTo(0);
    }
}
