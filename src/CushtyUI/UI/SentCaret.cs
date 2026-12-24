using System.Numerics;

namespace CushtyUI;

/// <summary>A caret as it was last sent, and what it was sent for: nothing is sent again until that changes.</summary>
internal struct SentCaret
{
    public bool Shown;          // sent for the current focus
    public bool Hidden;         // sent with no caret drawn, as the field was read-only
    public Vector3 Place;       // its top, from the visual it is on, and its height
    public Vector3 InputAnchor; // where the input method's candidates go: the composition's start, else the caret
    public int Version;         // the version of the text and caret it was sent for,
    public int TextVersion;     // that of the text's layout,
    public Vector4 Box;         // and where that was
    public (int First, int End) Lines; // the lines its selection was drawn on: those the text had sent

    /// <summary>
    /// Where the input method's window goes: the anchor's line across the element with the caret, which is shown at
    /// <paramref name="rect"/>, and the anchor's x in it.
    /// </summary>
    public readonly (RectF Area, float CaretX) InputArea(RectF rect)
    {
        var area = new RectF(rect.X, rect.Y + InputAnchor.Y, rect.Width, InputAnchor.Z);
        return (area, Math.Clamp(InputAnchor.X, 0, rect.Width));
    }
}
