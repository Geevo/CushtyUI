using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI;

/// <summary>
/// What a field typed in and stepped keeps, a <see cref="NumberState"/>, a <see cref="DecimalState"/> or a
/// <see cref="TimeState"/>: Up and Down and its two steppers move it, and what is typed is read when Enter is pressed
/// or the focus leaves it.
/// </summary>
public abstract class StepperState : ControlState
{
    // The steppers' parts: which way each steps.
    internal const int Up = 1;
    internal const int Down = -1;

    // A held stepper first repeats after this, then every StepRepeat.
    private const double StepDelay = 0.4;
    private const double StepRepeat = 0.06;

    private protected StepperState(TextEditor editor) => Editor = editor;

    /// <summary>The text being edited.</summary>
    public TextEditor Editor { get; }

    /// <summary>Moves it by <paramref name="steps"/> steps from what is typed; true if it changed.</summary>
    public abstract bool StepBy(int steps);

    /// <summary>Whether stepping would change what is typed: not at an end of its range.</summary>
    public abstract bool CanStep(int steps);

    /// <summary>Reads what is typed, putting the value back if it can't be read; true if the value changed.</summary>
    public abstract bool Commit();

    // Page Up and Page Down.
    private protected abstract bool StepPage(int direction);

    // Enter reads the text, then goes on, to a dialog's default button.
    /// <inheritdoc/>
    protected override bool OnKey(int key, KeyModifiers modifiers)
    {
        if ((modifiers & (KeyModifiers.Ctrl | KeyModifiers.Alt | KeyModifiers.Meta)) != 0)
        {
            return false;
        }

        switch (key)
        {
            case Keys.Up or Keys.Down:
                Tell(StepBy(key == Keys.Up ? Up : Down));
                return true;
            case Keys.PageUp or Keys.PageDown:
                Tell(StepPage(key == Keys.PageUp ? Up : Down));
                return true;
            case Keys.Enter or Keys.KeypadEnter:
                Tell(Commit());
                return false;
            default:
                return false;
        }
    }

    /// <inheritdoc/>
    protected override void OnFocus()
    {
        if (!Focused)
        {
            Tell(Commit());
        }
    }

    // A stepper steps as it is pressed, with the focus in the text, and repeats while it is held.
    /// <inheritdoc/>
    protected override bool OnPress(int part)
    {
        FocusMainPart();
        StepHeld(part, StepDelay);
        return true;
    }

    /// <inheritdoc/>
    protected override void OnTimer()
    {
        if (Held is { } part)
        {
            StepHeld(part, StepRepeat);
        }
    }

    /// <inheritdoc/>
    protected override void OnRelease() => Due = double.PositiveInfinity;

    private void StepHeld(int direction, double repeatDelay)
    {
        Tell(StepBy(direction));
        Due = CanStep(direction) ? Now + repeatDelay : double.PositiveInfinity;
    }

    private protected void Tell(bool changed)
    {
        Redraw();
        if (changed)
        {
            Send();
        }
    }
}
