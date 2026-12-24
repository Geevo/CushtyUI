/// <summary>
/// The idle screen: with no key for a while (two minutes, unless Settings says otherwise) the tiles leave, and the
/// clock drifts through a room that takes each app's colours in turn. Any key brings the tiles back, and does nothing
/// else. After a while the TV may start its own screensaver and go to sleep as it would.
/// </summary>
public sealed partial class LauncherApp
{
    private const double KeepOnFor = 15 * 60;
    private const double ClockMoves = 45;  // so nothing stays lit in one place
    private const double ColorsLast = 20;
    private const float IdleClockWidth = 420;

    // Where the clock goes in turn, as its share of the room there is for it.
    private static readonly (float X, float Y)[] ClockPlaces =
        [(0.5f, 0.45f), (0.12f, 0.8f), (0.85f, 0.2f), (0.2f, 0.15f), (0.8f, 0.75f), (0.45f, 0.95f)];

    private static readonly SpringSpec ClockDrift = new(9, 0);

    private readonly KeyState _wakingKey = new();
    private readonly KeyState _anyKey = new();
    private double _idleAt = double.PositiveInfinity;
    private double? _idleSince;
    private bool _keepsOn;

    // The app whose colours the room has now.
    private ShelfApp? IdleApp()
    {
        List<ShelfApp> all = [.. _top, .. _rest];
        int turn = (int)((Now - (_idleSince ?? Now)) / ColorsLast);
        return all.Count == 0 ? null : all[turn % all.Count];
    }

    private void IdleScreen(double since)
    {
        DateTime now = DateTime.Now;
        double away = Now - since;
        RenderAt(Now + 60 - now.Second);
        RenderAt(since + ((Math.Floor(away / ColorsLast) + 1) * ColorsLast));
        int move = (int)(away / ClockMoves);
        RenderAt(since + ((move + 1) * ClockMoves));
        if (_keepsOn)
        {
            At(since + KeepOnFor, LetSleepCommand);
        }

        (float acrossShare, float downShare) = ClockPlaces[move % ClockPlaces.Length];
        float across = SideMargin + (acrossShare * (ScreenWidth - (2 * SideMargin) - IdleClockWidth));
        float down = 40 + (downShare * (ScreenHeight - 80 - 170));
        using (Column(id: "idle", label: "Idle").Absolute(0, 0).Size(ScreenWidth, ScreenHeight)
            .Transition(Transition.Fade(SpringSpec.Smooth))
            .Focusable().FocusRing(false).OnKey(_wakingKey, WakeCommand).OnClick(WakeCommand))
        {
            using (Column().Absolute(0, 0).Width(IdleClockWidth).ItemsCenter()
                .Translate(across, down).Animate(ClockDrift))
            {
                ClockTime(now, 150);
                Text($"{now:dddd d MMMM}").Lead().TextColor(White.WithAlpha(0.75f));
            }
        }
    }

    // A key was pressed: the wait begins again. The TV's own screensaver is held off while it lasts, since that may
    // start sooner; with the idle screen off, the TV does as it always would.
    private void Touched()
    {
        bool idles = _options.IdleMinutes > 0;
        _idleAt = idles ? Now + (_options.IdleMinutes * 60) : double.PositiveInfinity;
        KeepOn(idles);
    }

    private void KeepOn(bool on)
    {
        if (_keepsOn != on)
        {
            _keepsOn = on;
            _source.KeepScreenOn(on);
        }
    }

    [Command]
    private void AnyKey()
    {
        _anyKey.Handled = false;
        Touched();
        HearKey(_anyKey);
    }

    [Command]
    private void Idle()
    {
        PutDown();
        _menuFor = null;
        _pressed = null;
        _searching = false;
        _settings = null;
        _idleSince = Now;
        Focus("idle");
    }

    [Command]
    private void LetSleep() => KeepOn(false);

    [Command]
    private void Wake()
    {
        Touched();
        if (_idleSince != null)
        {
            _idleSince = null;
            KeepFocus();
        }
    }
}
