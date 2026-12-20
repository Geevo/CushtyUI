using GpuCs.Platform;

namespace GpuCs.UI;

/// <summary>
/// App-owned state of <c>Results</c>: a search field and the list of what it found, the keys staying in the field.
/// Down and Up light a result, Enter takes the lit one as a click on it would, and typing lights the first again, so
/// Enter takes the best. Keep one per search and pass it to <c>Results</c> and each <c>Result</c> every render.
/// </summary>
public sealed class ResultsState : ControlState
{
    // How far Page Down and Page Up move.
    private const int PageRows = 8;

    /// <summary>The result lit, which Enter takes, counted from 0 in the order they're made; -1 for none.</summary>
    public int Active { get; private set; } = -1;

    /// <summary>How many results the last render made.</summary>
    public int Count { get; private set; }

    // The results made so far in this render, each given the next number.
    private int _made;

    // Typed since the keys or a click last lit one: the first is lit when there are results, as many renders on as
    // they take to come (a search that runs while the app waits lists none at first).
    private bool _firstWanted;

    // The first lit by typing is brought into view even where it was lit already.
    private bool _revealFirst;

    internal void Begin() => _made = 0;

    internal int Next() => _made++;

    /// <summary>Lights none, and none is lit until the keys or a click light one.</summary>
    public void Clear()
    {
        Active = -1;
        _firstWanted = false;
    }

    // What the app shows now is known. Whenever this changes which is lit, the one lit now is brought into view and
    // drawn lit next frame: what Enter takes is always the one shown lit. After typing it's the first, once there's
    // one; with fewer results than the one lit, the last.
    protected override void OnRendered()
    {
        Count = _made;
        int lit = Active;
        if (_firstWanted && Count > 0)
        {
            lit = 0;
            _firstWanted = false;
        }

        lit = Math.Min(lit, Count - 1);
        bool changed = lit != Active;
        if (lit >= 0 && (changed || _revealFirst))
        {
            RevealPart(lit);
        }

        if (changed)
        {
            Active = lit;
            Redraw();
        }

        _revealFirst = false;
    }

    // Typing lights the first result, whatever the list will be for the new text, and brings it into view.
    protected override void OnEdited()
    {
        Active = 0;
        _firstWanted = true;
        _revealFirst = true;
        Redraw();
    }

    // A click lights what it took, then its own message runs.
    protected override void OnClick(int part)
    {
        Active = part;
        _firstWanted = false;
        Redraw();
    }

    protected override bool OnKey(int key, KeyModifiers modifiers)
    {
        if ((modifiers & (KeyModifiers.Ctrl | KeyModifiers.Alt | KeyModifiers.Meta | KeyModifiers.Shift)) != 0
            || Count == 0)
        {
            return false;
        }

        switch (key)
        {
            case Keys.Down:
                return Light(Active + 1);
            case Keys.Up:
                return Light(Math.Max(Active - 1, 0));
            case Keys.PageDown:
                return Light(Math.Max(Active, 0) + PageRows);
            case Keys.PageUp:
                return Light(Math.Max(Active - PageRows, 0));
            case Keys.Enter or Keys.KeypadEnter when Active >= 0:
                ClickOn(Active);
                return true;
            default:
                return false;
        }
    }

    private bool Light(int result)
    {
        _firstWanted = false;
        Active = Math.Clamp(result, 0, Count - 1);
        RevealPart(Active);
        Redraw();
        return true;
    }
}
