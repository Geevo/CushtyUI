using System.Numerics;
using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public readonly record struct TouchMsg(int Row);

/// <summary>A list 300 px tall of 40 rows 30 px tall, each counting its clicks.</summary>
internal sealed class TouchApp : UiApp<TouchMsg>
{
    public const int Rows = 40, RowHeight = 30, ListHeight = 300;
    public static readonly string[] Names = [.. Enumerable.Range(0, Rows).Select(row => $"Row {row}")];
    public const int Discard = -1;
    public readonly int[] Clicks = new int[Rows];
    public bool Asking;
    public int Discards;

    public void Rerender() => Invalidate();

    protected override void Render(Ui<TouchMsg> ui)
    {
        using (ui.Column().Key(1).Width(200).Height(ListHeight).Scroll().Gap(0).Fill(Scenes.Panel).Label("List")
            .Begin())
        {
            for (int row = 0; row < Rows; row++)
            {
                ui.Text(Names[row]).Key(row).Height(RowHeight).Padding(8, 6).OnClick(new TouchMsg(row));
            }
        }

        if (Asking)
        {
            using (ui.Dialog(key: 2, label: "Unsaved").Begin())
            {
                ui.Button(new TouchMsg(Discard), "Discard").Key(1);
            }
        }
    }

    protected override void Update(UiContext ui, TouchMsg message)
    {
        if (message.Row == Discard)
        {
            Discards++;
        }
        else
        {
            Clicks[message.Row]++;
        }
    }
}

// One button at one place, which the test swaps for another of another key, or takes away.
internal sealed class SwapApp : UiApp<TouchMsg>
{
    public const int Preview = 1, Discard = 2;
    public int Shown = Preview;
    public readonly int[] Presses = new int[3];

    public void Rerender() => Invalidate();

    protected override void Render(Ui<TouchMsg> ui)
    {
        string name = Shown == Preview ? "Preview" : "Discard";
        if (Shown != 0)
        {
            ui.Button(new TouchMsg(Shown), name).Key(Shown).Absolute(40, 40).Size(120, 40);
        }
    }

    protected override void Update(UiContext ui, TouchMsg message) => Presses[message.Row]++;
}

// A finger on a touch screen came as SDL's mouse events made from it: a tap clicked, but a pan was a press and a drag,
// which selects or drags rather than scrolls, and a flick stopped dead as the finger lifted. Touches come as touch
// events now, and TouchGestures makes a tap a click, a pan a scroll and a flick a fling.
public class TouchTests
{
    private const float MaxScroll = (TouchApp.Rows * TouchApp.RowHeight) - TouchApp.ListHeight;

    private static (HeadlessHost Host, TouchApp App) Make(FontLibrary fonts)
    {
        var app = new TouchApp();
        var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts, Render = false });
        host.Settle();
        return (host, app);
    }

    private static float Scrolled(HeadlessHost host)
    {
        host.Snapshot.TryGetScrollOffset(host.Find("List").VisualId, out Vector2 offset);
        return offset.Y;
    }

    [Test]
    public async Task ATapClicksWhatItsOnAndLeavesNothingHovered()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var (host, app) = Make(fonts);
        using (host)
        {
            SemanticNode row = host.Find("Row 3");
            host.Tap(row.Bounds.X + 20, row.Bounds.Y + 10);
            host.Settle();
            await Assert.That(app.Clicks[3]).IsEqualTo(1);
            await Assert.That(app.Clicks.Sum()).IsEqualTo(1);
            await Assert.That(host.Find("Row 3").Is(SemanticState.Hovered)).IsFalse();
        }
    }

    // A tap was pressed as it lifted, on what was there then: a finger that went down on the list and lifted where a
    // dialog had opened since pressed the dialog's Discard. It presses nothing when what's under it changed.
    [Test]
    public async Task ATapPressesNothingThatCameUnderTheFingerAfterItWentDown()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var (host, app) = Make(fonts);
        using (host)
        {
            app.Asking = true;
            app.Rerender();
            host.Settle();
            RectF discard = host.Find("Discard", Role.Button).Bounds;
            float x = discard.X + (discard.Width / 2), y = discard.Y + (discard.Height / 2);
            app.Asking = false;
            app.Rerender();
            host.Settle();
            host.TouchDown(x, y);
            app.Asking = true;
            app.Rerender();
            host.Settle();
            host.TouchUp(x, y);
            host.Settle();
            await Assert.That(app.Discards).IsEqualTo(0);
            await Assert.That(app.Clicks.Sum()).IsEqualTo(0);

            // A tap on it now that it's there presses it.
            host.Tap(x, y);
            host.Settle();
            await Assert.That(app.Discards).IsEqualTo(1);
        }
    }

    // What was under the finger was known by its visual id, which is used again: Preview touched, gone for a render,
    // and Discard put at its place took its id, so the lift pressed Discard. It's known as the element it was.
    [Test]
    public async Task ATapPressesNothingThatTookTheVisualIdOfWhatItWentDownOn()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SwapApp();
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts, Render = false });
        host.Settle();
        int preview = host.Find("Preview", Role.Button).VisualId;
        host.TouchDown(100, 60);
        app.Shown = 0;
        app.Rerender();
        host.Settle();
        app.Shown = SwapApp.Discard;
        app.Rerender();
        host.Settle();
        await Assert.That(host.Find("Discard", Role.Button).VisualId).IsEqualTo(preview);
        host.TouchUp(100, 60);
        host.Settle();
        await Assert.That(app.Presses[SwapApp.Discard]).IsEqualTo(0);
        await Assert.That(app.Presses[SwapApp.Preview]).IsEqualTo(0);

        host.Tap(100, 60);
        host.Settle();
        await Assert.That(app.Presses[SwapApp.Discard]).IsEqualTo(1);
    }

    // Touch events can come far apart. A finger that lifted 140 px from where it went down, with no move between, was
    // a tap on the row it began on; with moves 10 and 40 px along, the lift's 100 px more didn't scroll. Where it
    // lifts is a move too, and what's past the slop scrolls however few moves came.
    [Test]
    [Arguments(0)]
    [Arguments(2)]
    public async Task AFewFarApartTouchEventsPanTheWholeWay(int moves)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var (host, app) = Make(fonts);
        using (host)
        {
            host.TouchDown(100, 250);
            if (moves > 0)
            {
                host.TouchMove(100, 240);
                host.TouchMove(100, 210);
            }

            host.Advance(0.3); // held still before it lifts, so it doesn't fling
            host.TouchUp(100, 110);
            host.Settle();
            await Assert.That(Scrolled(host)).IsEqualTo(140 - TouchGestures.Slop).Within(1f);
            await Assert.That(app.Clicks.Sum()).IsEqualTo(0);
        }
    }

    [Test]
    public async Task APanScrollsWithTheFingerAndClicksNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var (host, app) = Make(fonts);
        using (host)
        {
            // Up 200 px and held still before it lifts: the list moves as far, less the slop, and doesn't fling.
            host.Pan(100, 250, 100, 50, seconds: 0.5, steps: 20, release: false);
            host.Advance(0.3);
            host.TouchUp(100, 50);
            host.Settle();
            await Assert.That(Scrolled(host)).IsEqualTo(200 - TouchGestures.Slop).Within(1f);
            await Assert.That(app.Clicks.Sum()).IsEqualTo(0);

            // Back down: the list follows the finger down.
            host.Pan(100, 50, 100, 150, seconds: 0.5, steps: 20, release: false);
            host.Advance(0.3);
            host.TouchUp(100, 150);
            host.Settle();
            float back = (200 - TouchGestures.Slop) - (100 - TouchGestures.Slop);
            await Assert.That(Scrolled(host)).IsEqualTo(back).Within(1f);
            await Assert.That(app.Clicks.Sum()).IsEqualTo(0);
        }
    }

    [Test]
    public async Task AFlickFlingsOnSlowingAndATouchStopsIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var (host, app) = Make(fonts);
        using (host)
        {
            // 100 px up in a tenth of a second, lifting as it moves: 1,000 px a second.
            host.Pan(100, 250, 100, 150, seconds: 0.1, steps: 12);
            float released = Scrolled(host);
            host.Advance(0.1);
            float soon = Scrolled(host);
            host.Advance(0.1);
            float later = Scrolled(host);
            await Assert.That(soon).IsGreaterThan(released + 20);
            await Assert.That(later - soon).IsLessThan(soon - released); // slowing
            host.Settle();
            float end = Scrolled(host);
            // About 400 px further at 1,000 px a second for a decay of 0.4 s, within what the list holds.
            await Assert.That(end - (100 - TouchGestures.Slop)).IsGreaterThan(300f);
            await Assert.That(end).IsLessThan(MaxScroll);

            // Once it's stopped, nothing ticks.
            int frames = host.FramesRendered;
            host.Advance(0.5);
            await Assert.That(host.FramesRendered).IsEqualTo(frames);

            // Flung again and touched as it goes: it stops there, and the touch clicks nothing.
            host.Pan(100, 250, 100, 200, seconds: 0.05, steps: 6);
            host.Advance(0.05);
            SemanticNode row = host.Semantics().First(node => node.Name.StartsWith("Row ", StringComparison.Ordinal)
                && node.Bounds.Y > 100);
            host.Tap(row.Bounds.X + 20, row.Bounds.Y + 10);
            float touched = Scrolled(host);
            host.Settle();
            await Assert.That(Scrolled(host)).IsEqualTo(touched).Within(8f);
            await Assert.That(app.Clicks.Sum()).IsEqualTo(0);
        }
    }

    [Test]
    public async Task TwoQuickTapsTogetherAreADoubleClick()
    {
        var gestures = new TouchGestures();
        var made = new PlatformEvent[4];
        gestures.Touch(new PlatformEvent { Kind = PlatformEventKind.TouchDown, X = 50, Y = 50 }, 1.0, made);
        int count = gestures.Touch(new PlatformEvent { Kind = PlatformEventKind.TouchUp, X = 50, Y = 50 }, 1.05, made);
        await Assert.That(count).IsEqualTo(4);
        await Assert.That((made[1].Kind, made[1].Button, made[1].Clicks))
            .IsEqualTo((PlatformEventKind.PointerDown, PointerButton.Left, (byte)1));

        gestures.Touch(new PlatformEvent { Kind = PlatformEventKind.TouchDown, X = 56, Y = 48 }, 1.25, made);
        gestures.Touch(new PlatformEvent { Kind = PlatformEventKind.TouchUp, X = 56, Y = 48 }, 1.3, made);
        await Assert.That(made[1].Clicks).IsEqualTo((byte)2);

        // Too late, or too far, starts again.
        gestures.Touch(new PlatformEvent { Kind = PlatformEventKind.TouchDown, X = 56, Y = 48 }, 2.0, made);
        gestures.Touch(new PlatformEvent { Kind = PlatformEventKind.TouchUp, X = 56, Y = 48 }, 2.05, made);
        await Assert.That(made[1].Clicks).IsEqualTo((byte)1);
        gestures.Touch(new PlatformEvent { Kind = PlatformEventKind.TouchDown, X = 150, Y = 48 }, 2.2, made);
        gestures.Touch(new PlatformEvent { Kind = PlatformEventKind.TouchUp, X = 150, Y = 48 }, 2.25, made);
        await Assert.That(made[1].Clicks).IsEqualTo((byte)1);

        // A cancelled touch does nothing.
        gestures.Touch(new PlatformEvent { Kind = PlatformEventKind.TouchDown, X = 150, Y = 48 }, 3.0, made);
        gestures.Touch(new PlatformEvent { Kind = PlatformEventKind.TouchCancel }, 3.05, made);
        count = gestures.Touch(new PlatformEvent { Kind = PlatformEventKind.TouchUp, X = 150, Y = 48 }, 3.1, made);
        await Assert.That(count).IsEqualTo(0);
    }
}
