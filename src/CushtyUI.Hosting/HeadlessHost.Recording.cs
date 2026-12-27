using CushtyUI.Diagnostics;
using CushtyUI.Hosting.Filming;
using CushtyUI.Platform;

namespace CushtyUI.Hosting;

// What a recording asks of the host: every step of the clock comes by StepTo, and every press by Press.
public sealed partial class HeadlessHost
{
    private const double FilmedSettleSeconds = 0.5;
    private const double FilmedScrollSeconds = 0.6;

    private Recording? _recording; // the root's, whichever window it films
    private Hand? _hand;

    /// <summary>
    /// Films this window from now until the recording is disposed: to an <c>.mp4</c>, which needs ffmpeg on the PATH,
    /// or to a folder of PNGs, a name with no extension, in place of the frames an earlier film left there.
    /// <paramref name="fps"/> is frames a second of the app's time, not of real time, so a slow machine drops none.
    /// With <paramref name="blur"/> each frame is the mean of that many moments, 4 or 8, and what moves is blurred as a
    /// camera would. <paramref name="sound"/> is a music or speech file laid under an <c>.mp4</c> from its start, faded
    /// out where the film ends. Needs <see cref="HeadlessOptions.Render"/>.
    /// </summary>
    public Recording Record(string path, int fps = 60, int blur = 1, string? sound = null)
    {
        if (_root._recording is { } running)
        {
            throw new InvalidOperationException($"{running.Path} is still being recorded: end it first.");
        }

        _ = DrawingRenderer; // says so if there is none
        Pump();
        var recording = new Recording(this, path, fps, blur, sound);
        _root._recording = recording;
        return recording;
    }

    /// <summary>What is being recorded, from any of the app's windows.</summary>
    internal Recording? RecordingNow => _root._recording;

    internal void EndRecording() => _root._recording = null;

    /// <summary>The mouse and keyboard of a person at this window, which take time.</summary>
    internal Hand Hand => _hand ??= new Hand(this);

    /// <summary>The hand while the app is recorded; null otherwise, when input takes no time.</summary>
    private Hand? FilmedHand => _root._recording is null ? null : Hand;

    /// <summary>
    /// Takes the pointer to a point: at once, unless it is given a time or the app is recorded.
    /// </summary>
    internal void MoveTo(float x, float y, double? over = null)
    {
        if (over is null && FilmedHand is null)
        {
            PointerMove(x, y);
        }
        else
        {
            Hand.MoveTo(x, y, over);
        }
    }

    /// <summary>How long scrolling to an element takes on film; 0, the app's own speed, otherwise.</summary>
    private double ScrollSeconds => _root._recording is null ? 0 : FilmedScrollSeconds;

    // On film the last pixel of a scroll isn't waited for, nor motion that was there before it.
    private void SettleScroll()
    {
        const double Nearly = 1.5; // times the scroll's length: a thousandth of the way is left
        if (_root._recording is null)
        {
            Settle();
            return;
        }

        Pump();
        double end = Now + (FilmedScrollSeconds * Nearly);
        while (AnyMoving() && Now < end)
        {
            StepTo(Math.Min(end, Now + FrameSeconds));
        }
    }

    /// <summary>Whether a pointer event has said where <see cref="Pointer"/> is.</summary>
    internal bool PointerSeen { get; private set; }

    /// <summary>Whether a mouse button is down.</summary>
    internal bool ButtonHeld { get; private set; }

    /// <summary>Whether there is still a window to film.</summary>
    internal bool CanBeFilmed => Window.IsOpen && !QuitRequested && !_root.QuitRequested;

    /// <summary>How far apart what a hand does is on the clock: a film's pictures while there is one.</summary>
    internal double FrameSeconds => _root._recording?.Step ?? 1.0 / 60;

    /// <summary>Takes the clock on to a time and handles what is due, filming what lies between.</summary>
    internal void StepTo(double time)
    {
        if (_root._recording is { } recording)
        {
            recording.StepTo(time);
        }
        else
        {
            SetTime(time);
        }
    }

    // What waits on the clock carries on at the time it waited for, not at the next frame's: a countdown of short waits
    // would run late by a part of a frame each.
    internal void SetTime(double time)
    {
        while (Clock.NextDue is var due && due < time)
        {
            Clock.Set(Math.Max(Now, due));
            Pump();
        }

        Clock.Set(time);
        Pump();
    }

    internal void PostMove(float x, float y, KeyModifiers modifiers = KeyModifiers.None) =>
        Post(new PlatformEvent { Kind = PlatformEventKind.PointerMove, X = x, Y = y, Modifiers = modifiers });

    // Moves to a point, presses the button and lets go. On film the pointer travels there and the button stays down for
    // as long as a click takes; otherwise it is all in one pump.
    private void Press(PointerButton button, float x, float y, KeyModifiers modifiers, byte clicks)
    {
        FilmedHand?.MoveTo(x, y);
        PostMove(x, y);
        PostButton(PlatformEventKind.PointerDown, button, x, y, modifiers, clicks);
        FilmedHand?.HoldButton();
        PostButton(PlatformEventKind.PointerUp, button, x, y, modifiers, clicks);
        Pump();
    }

    private void PostButton(
        PlatformEventKind kind, PointerButton button, float x, float y, KeyModifiers modifiers, byte clicks) =>
        Post(new PlatformEvent
        {
            Kind = kind,
            Button = button,
            X = x,
            Y = y,
            Clicks = clicks,
            Modifiers = modifiers,
        });

    /// <summary>The size of the pictures the renderer draws, in pixels.</summary>
    internal (int Width, int Height) DrawnSize => (DrawingRenderer.PixelWidth, DrawingRenderer.PixelHeight);

    /// <summary>Draws the window as it is now and reads it into a picture of <see cref="DrawnSize"/>.</summary>
    internal void CaptureInto(RgbaImage image)
    {
        Compositor.Invalidate();
        Frame();
        DrawingRenderer.ReadPixels(image.Pixels);
    }

    internal static (float X, float Y) MiddleOf(SemanticNode node) =>
        (node.Bounds.X + (node.Bounds.Width / 2), node.Bounds.Y + (node.Bounds.Height / 2));
}
