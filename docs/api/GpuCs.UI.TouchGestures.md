# TouchGestures

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Sealed class: Turns one finger's touches into what a page already takes from a mouse and a wheel. A tap is a click where it was, a second one soon after and near it a double click. A finger that moves past `TouchGestures.Slop` pans: what is under where it went down scrolls with it, and when it lets go moving, the scroll goes on, slowing, as a fling. A touch while a fling runs stops it and clicks nothing. Nothing is pressed until a tap ends, so a pan never presses the button it starts on, and the pointer leaves after a tap, as a finger has no hover.

- `TouchGestures()`
- `static float DoubleTapDistance = 24`: How near, in logical px, a tap after another makes a double click.
- `static double DoubleTapSeconds = 0.5`: How soon, in seconds, a tap after another makes a double click.
- `static double FlingDecaySeconds = 0.4`: How fast a fling slows: its speed falls by e every this many seconds, so it goes on for this long times its speed at the release.
- `static float FlingMaxSpeed = 8000`: The fastest a fling starts, in logical px a second.
- `static double FlingStep = 0.008333333333333333`: How often a fling scrolls, in seconds.
- `static float FlingStopSpeed = 40`: The speed, in logical px a second, under which a fling stops, and a release starts none.
- `bool Flinging { get; }`: Whether a fling is running.
- `double NextStep { get; }`: When the fling wants its next step (`Step`), as a clock time; infinity with no fling running.
- `static float Slop = 10`: How far a finger moves, in logical px, before a touch is a pan and not a tap.
- `int Step(double now, Span<PlatformEvent> made)`: The fling's step at clock time `now`: the scroll it makes since the last, written into `made`; returns how many events (0 or 1).
- `int Touch(in PlatformEvent touch, double now, Span<PlatformEvent> made)`: Takes a touch event (`PlatformEventKind.TouchDown`, Move, Up or Cancel) at clock time `now`, writing what it makes into `made` (four will always do): returns how many.
