using GpuCs.Imaging;

namespace GpuCs.UI;

/// <summary>
/// App-owned state of a <see cref="Ui{TMsg}.Select"/>: keep one instance per select and pass it on every render.
/// The element tree opens and closes the list itself (no message) and writes <see cref="Selected"/> when an
/// option is picked, then delivers the select's message.
/// </summary>
public sealed class SelectState(int selected = 0)
{

    /// <summary>Index of the selected option.</summary>
    public int Selected { get; set; } = selected;

    /// <summary>The list is open.</summary>
    public bool IsOpen { get; internal set; }

    /// <summary>Closes the list (for an app that wants to, say on a shortcut).</summary>
    public void Close() => IsOpen = false;

    /// <summary>Binds the current render's options for keyboard navigation and type-ahead.</summary>
    public void BindOptions(SelectOption[] options) => Options = options;

    // The options of the last render (the app's array, not copied), for the keys that work without the list's
    // elements: Up and Down on the closed button, and type-ahead.
    internal SelectOption[] Options = [];

    // Type-ahead: what has been typed, and when (a pause of a second starts over).
    internal readonly char[] Typed = new char[32];
    internal int TypedLength;
    internal double TypedAt = double.NegativeInfinity;
    internal bool OpenedByKey;
}

/// <summary>One option of a <see cref="Ui{TMsg}.Select"/>: a label, optionally a second line and an icon.</summary>
public readonly record struct SelectOption(
    string Label,
    string? Secondary = null,
    VectorPath? Icon = null,
    bool Disabled = false)
{
    public static implicit operator SelectOption(string label) => new(label);
}
