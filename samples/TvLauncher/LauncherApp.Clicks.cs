/// <summary>
/// The clicks of the remote's keys: one as an arrow moves the focus, OK presses or Back leaves. An arrow with nowhere
/// to go is silent, as on the TV's own home screen. Android clicks for an app made of its own views; this one asks.
/// </summary>
public sealed partial class LauncherApp
{
    private const double MoveTime = 0.1; // the focus follows its arrow well within this, or something else moved it

    private double _arrowAt = double.NegativeInfinity;

    private void Click(ClickKind kind)
    {
        _arrowAt = double.NegativeInfinity;
        if (_options.Clicks != ClickSound.Off)
        {
            _source.Play(_options.Clicks, kind);
        }
    }

    // Every key nothing inside has taken: an arrow about to move the focus, or OK on a button.
    private void HearKey(KeyState key)
    {
        if (key.Key is Keys.Left or Keys.Right or Keys.Up or Keys.Down)
        {
            _arrowAt = Now;
        }
        else if (key.Key == Keys.Enter && !key.Repeat)
        {
            Click(ClickKind.Press);
        }
    }

    // The focus went somewhere: by an arrow, or on its own, which is silent.
    private void HearMove()
    {
        if (Now - _arrowAt < MoveTime)
        {
            Click(ClickKind.Move);
        }
    }
}
