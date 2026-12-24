using CushtyUI.Platform;

namespace CushtyUI;

/// <summary>
/// Turns one finger's touches into what a page already takes from a mouse and a wheel. A tap is a click where it
/// was, a second one soon after and near it a double click. A finger that moves past <see cref="Slop"/> pans: what
/// is under where it went down scrolls with it, and when it lets go moving, the scroll goes on, slowing, as a fling.
/// A touch while a fling runs stops it and clicks nothing. Nothing is pressed until a tap ends, so a pan never presses
/// the button it starts on, and the pointer leaves after a tap, as a finger has no hover.
/// </summary>
internal sealed class TouchGestures
{
    /// <summary>How far a finger moves, in logical px, before a touch is a pan and not a tap.</summary>
    public const float Slop = 10;

    /// <summary>How soon, in seconds, a tap after another makes a double click.</summary>
    public const double DoubleTapSeconds = 0.5;

    /// <summary>How near, in logical px, a tap after another makes a double click.</summary>
    public const float DoubleTapDistance = 24;

    /// <summary>
    /// How fast a fling slows: its speed falls by e every this many seconds, so it goes on for this long times its
    /// speed at the release.
    /// </summary>
    public const double FlingDecaySeconds = 0.4;

    /// <summary>The speed, in logical px a second, under which a fling stops, and a release starts none.</summary>
    public const float FlingStopSpeed = 40;

    /// <summary>The fastest a fling starts, in logical px a second.</summary>
    public const float FlingMaxSpeed = 8000;

    /// <summary>How often a fling scrolls, in seconds.</summary>
    public const double FlingStep = 1.0 / 120;

    // The release's speed is measured over the last this many seconds of the pan; a finger still that long before
    // it lifts flings nothing.
    private const double VelocityWindow = 0.1;
    private const int MaxSamples = 16;

    private readonly double[] _sampleTimes = new double[MaxSamples];
    private readonly float[] _sampleX = new float[MaxSamples], _sampleY = new float[MaxSamples];
    private int _sampleCount, _sampleNext;

    private bool _down, _panning, _stoppedFling;
    private float _startX, _startY, _lastX, _lastY;

    private double _lastTapTime = double.NegativeInfinity;
    private float _lastTapX, _lastTapY;
    private byte _tapClicks;

    private bool _flinging;
    private float _flingX, _flingY, _flingSpeedX, _flingSpeedY;
    private double _flingLast;

    /// <summary>
    /// When the fling wants its next step (<see cref="Step"/>), as a clock time; infinity with no fling running.
    /// </summary>
    public double NextStep => _flinging ? _flingLast + FlingStep : double.PositiveInfinity;

    /// <summary>Whether a fling is running.</summary>
    public bool Flinging => _flinging;

    /// <summary>
    /// Takes a touch event (<see cref="PlatformEventKind.TouchDown"/>, Move, Up or Cancel) at clock time
    /// <paramref name="now"/>, writing what it makes into <paramref name="made"/> (four will always do): returns
    /// how many.
    /// </summary>
    public int Touch(in PlatformEvent touch, double now, Span<PlatformEvent> made)
    {
        switch (touch.Kind)
        {
            case PlatformEventKind.TouchDown:
                _stoppedFling = _flinging;
                _flinging = false;
                _down = true;
                _panning = false;
                _startX = _lastX = touch.X;
                _startY = _lastY = touch.Y;
                _sampleCount = _sampleNext = 0;
                Sample(now, touch.X, touch.Y);
                return 0;
            case PlatformEventKind.TouchMove:
                return _down ? Move(in touch, now, made) : 0;
            case PlatformEventKind.TouchUp:
                return _down ? Up(in touch, now, made) : 0;
            case PlatformEventKind.TouchCancel:
                _down = false;
                _panning = false;
                return 0;
            default:
                return 0;
        }
    }

    /// <summary>
    /// The fling's step at clock time <paramref name="now"/>: the scroll it makes since the last, written into
    /// <paramref name="made"/>; returns how many events (0 or 1).
    /// </summary>
    public int Step(double now, Span<PlatformEvent> made)
    {
        if (!_flinging || now <= _flingLast)
        {
            return 0;
        }

        // The speed falls as exp(-t / decay): the distance since the last step is its integral over the gap.
        double gap = now - _flingLast;
        double fade = Math.Exp(-gap / FlingDecaySeconds);
        float distance = (float)(FlingDecaySeconds * (1 - fade));
        float deltaX = _flingSpeedX * distance, deltaY = _flingSpeedY * distance;
        _flingSpeedX *= (float)fade;
        _flingSpeedY *= (float)fade;
        _flingLast = now;
        if (MathF.Sqrt((_flingSpeedX * _flingSpeedX) + (_flingSpeedY * _flingSpeedY)) < FlingStopSpeed)
        {
            _flinging = false;
        }

        made[0] = Scroll(_flingX, _flingY, deltaX, deltaY, timestamp: 0);
        return 1;
    }

    private int Move(in PlatformEvent touch, double now, Span<PlatformEvent> made)
    {
        Sample(now, touch.X, touch.Y);
        if (!_panning)
        {
            float awayX = touch.X - _startX, awayY = touch.Y - _startY;
            if ((awayX * awayX) + (awayY * awayY) < Slop * Slop)
            {
                return 0;
            }

            // A pan from the slop's edge on the way here: the slop itself doesn't scroll, so the page doesn't jump
            // as it starts, and what's past it does, though the finger's first move reported was already far.
            _panning = true;
            float away = MathF.Sqrt((awayX * awayX) + (awayY * awayY));
            _lastX = _startX + (awayX * Slop / away);
            _lastY = _startY + (awayY * Slop / away);
        }

        // The content follows the finger: a finger moving up moves it up, a positive delta.
        float deltaX = _lastX - touch.X, deltaY = _lastY - touch.Y;
        _lastX = touch.X;
        _lastY = touch.Y;
        if (deltaX == 0 && deltaY == 0)
        {
            return 0;
        }

        made[0] = Scroll(_startX, _startY, deltaX, deltaY, touch.Timestamp);
        return 1;
    }

    private int Up(in PlatformEvent touch, double now, Span<PlatformEvent> made)
    {
        _down = false;

        // Where it lifts is its last move: a finger that went past the slop with no move between pans, and one
        // panning scrolls the way from its last move.
        int scrolled = Move(in touch, now, made);
        if (_panning)
        {
            _panning = false;
            StartFling(now);
            return scrolled;
        }

        if (_stoppedFling)
        {
            return 0; // the touch that stopped a fling
        }

        bool follows = now - _lastTapTime <= DoubleTapSeconds
            && MathF.Abs(touch.X - _lastTapX) <= DoubleTapDistance
            && MathF.Abs(touch.Y - _lastTapY) <= DoubleTapDistance;
        _tapClicks = follows && _tapClicks < 3 ? (byte)(_tapClicks + 1) : (byte)1;
        _lastTapTime = now;
        _lastTapX = _startX;
        _lastTapY = _startY;
        made[0] = new PlatformEvent { Kind = PlatformEventKind.PointerMove, X = _startX, Y = _startY };
        made[1] = new PlatformEvent
        {
            Kind = PlatformEventKind.PointerDown,
            Button = PointerButton.Left,
            X = _startX,
            Y = _startY,
            Clicks = _tapClicks,
            Timestamp = touch.Timestamp,
        };
        made[2] = new PlatformEvent
        {
            Kind = PlatformEventKind.PointerUp,
            Button = PointerButton.Left,
            X = _startX,
            Y = _startY,
            Clicks = _tapClicks,
            Timestamp = touch.Timestamp,
        };
        made[3] = new PlatformEvent { Kind = PlatformEventKind.PointerLeave };
        return 4;
    }

    // The pan's speed over its last VelocityWindow seconds carries on as a fling.
    private void StartFling(double now)
    {
        int oldest = -1;
        for (int sample = 0; sample < _sampleCount; sample++)
        {
            int slot = (_sampleNext - 1 - sample + MaxSamples) % MaxSamples;
            if (now - _sampleTimes[slot] > VelocityWindow)
            {
                break;
            }

            oldest = slot;
        }

        int newest = (_sampleNext - 1 + MaxSamples) % MaxSamples;
        double span = oldest < 0 ? 0 : now - _sampleTimes[oldest];
        if (oldest < 0 || oldest == newest || span <= 0)
        {
            return;
        }

        float speedX = (float)((_sampleX[oldest] - _sampleX[newest]) / span);
        float speedY = (float)((_sampleY[oldest] - _sampleY[newest]) / span);
        float speed = MathF.Sqrt((speedX * speedX) + (speedY * speedY));
        if (speed < FlingStopSpeed)
        {
            return;
        }

        float cap = Math.Min(1, FlingMaxSpeed / speed);
        _flingSpeedX = speedX * cap;
        _flingSpeedY = speedY * cap;
        _flingX = _startX;
        _flingY = _startY;
        _flingLast = now;
        _flinging = true;
    }

    private void Sample(double now, float x, float y)
    {
        _sampleTimes[_sampleNext] = now;
        _sampleX[_sampleNext] = x;
        _sampleY[_sampleNext] = y;
        _sampleNext = (_sampleNext + 1) % MaxSamples;
        _sampleCount = Math.Min(_sampleCount + 1, MaxSamples);
    }

    private static PlatformEvent Scroll(float x, float y, float deltaX, float deltaY, long timestamp) =>
        new() { Kind = PlatformEventKind.Wheel, X = x, Y = y, DeltaX = deltaX, DeltaY = deltaY, Timestamp = timestamp };
}
