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

    internal void Begin() => _made = 0;

    internal int Next() => _made++;

    /// <summary>Lights none: the keys go back to moving in the field.</summary>
    public void Clear()
    {
        Active = -1;
    }

    // What the app shows now is known: a lit result past the end goes to the last.
    protected override void OnRendered()
    {
        Count = _made;
        if (Active >= Count)
        {
            Active = Count - 1;
        }
    }

    // Typing lights the first result, whatever the list will be for the new text.
    protected override void OnEdited()
    {
        Active = 0;
        Redraw();
    }

    // A click lights what it took, then its own message runs.
    protected override void OnClick(int part)
    {
        Active = part;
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
        Active = Math.Clamp(result, 0, Count - 1);
        RevealPart(Active);
        Redraw();
        return true;
    }
}
