using CushtyUI.Platform;

namespace CushtyUI;

/// <summary>
/// App-owned state of <c>Results</c>: a search field and the list of what it found, the keys staying in the field.
/// Down and Up light a result, Enter takes the lit one as a click on it would, and typing lights the first again, so
/// Enter takes the best. A disabled result is passed over. Keep one per search and pass it to <c>Results</c> and each
/// <c>Result</c> every render.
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

    // Typed since the keys or a click last lit one: the first that can be taken is lit, each render, until one is
    // chosen. A search that waits before it runs lists the old results, then none or straight away the new.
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

    // What the app shows now is known. After typing, the first that can be taken is lit; after a choice, the one
    // chosen stays lit if it can be taken, and if not (gone past the end, or disabled) the next that can, else the one
    // before. Whenever this changes which is lit, it's brought into view and drawn lit next frame: what Enter takes
    // is always the one shown lit.
    /// <inheritdoc/>
    protected override void OnRendered()
    {
        Count = _made;
        int lit = -1;
        if (_firstWanted)
        {
            lit = PartAfter(null, 1) ?? -1;
        }
        else if (Active >= 0)
        {
            lit = PartAfter(Active - 1, 1) ?? PartAfter(Active, -1) ?? -1;
        }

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
    /// <inheritdoc/>
    protected override void OnEdited()
    {
        Active = 0;
        _firstWanted = true;
        _revealFirst = true;
        Redraw();
    }

    // A click lights what it took, then its own message runs.
    /// <inheritdoc/>
    protected override void OnClick(int part)
    {
        Active = part;
        _firstWanted = false;
        Redraw();
    }

    /// <inheritdoc/>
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
                return Light(Step(1, 1));
            case Keys.Up:
                return Light(Step(-1, 1));
            case Keys.PageDown:
                return Light(Step(1, PageRows));
            case Keys.PageUp:
                return Light(Step(-1, PageRows));
            case Keys.Enter or Keys.KeypadEnter when Active >= 0:
                ClickOn(Active);
                return true;
            default:
                return false;
        }
    }

    // The result that can be taken `rows` on from the one lit, down or up, stopping at the ends; from none, the first.
    private int Step(int step, int rows)
    {
        if (Active < 0)
        {
            return PartAfter(null, 1) ?? -1;
        }

        int at = Active;
        for (int row = 0; row < rows && PartAfter(at, step) is { } next; row++)
        {
            at = next;
        }

        return at;
    }

    // A key that finds none to light leaves typing's wish for the first.
    private bool Light(int result)
    {
        if (result >= 0)
        {
            _firstWanted = false;
            Active = result;
            RevealPart(Active);
            Redraw();
        }

        return true;
    }
}
