using CushtyUI.Compositing;
using CushtyUI.Platform;

namespace CushtyUI.Tests;

/// <summary>
/// The time an input is measured from. A slider's move not yet sent as it's let go of is sent with the release, and
/// its time was kept: the next drag, however much later, was measured from it, and the live report of a run on the
/// desktop had an input that took 2.95 s to present.
/// </summary>
public class PacedInputStampTests
{
    [Test]
    public async Task ADragIsMeasuredFromItsOwnMoveNotOneBeforeTheLastRelease()
    {
        (ControlFixtures.Host host, ControlFixtures.ControlsApp app) = ControlFixtures.Start();
        Send(PlatformEventKind.PointerDown, 30, 1_000);
        Send(PlatformEventKind.PointerMove, 60, 2_000);
        Send(PlatformEventKind.PointerMove, 90, 3_000); // no frame since the last was sent, so it waits for one
        Send(PlatformEventKind.PointerUp, 90, 4_000);
        host.Frame();

        Send(PlatformEventKind.PointerDown, 90, 900_000);
        host.Frame();
        Send(PlatformEventKind.PointerMove, 120, 901_000);

        long oldest = long.MaxValue;
        host.Queue.Commit();
        while (host.Queue.TryDequeue(out CompositorCommand command))
        {
            if (command.InputTimestamp != 0)
            {
                oldest = Math.Min(oldest, command.InputTimestamp);
            }
        }

        await Assert.That(oldest).IsEqualTo(901_000);

        void Send(PlatformEventKind kind, float x, long timestamp)
        {
            var input = new PlatformEvent
            {
                Kind = kind,
                Button = PointerButton.Left,
                X = x,
                Y = 20,
                Clicks = 1,
                Timestamp = timestamp,
            };
            app.OnEvent(host.Ui, in input);
            app.OnEventsHandled(host.Ui);
        }
    }
}
