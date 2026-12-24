using CushtyUI.Imaging;

namespace CushtyUI;

/// <summary>
/// A few stock icons every app needs, outlined on a 24 px view box with round ends, for <c>ui.Icon</c> and
/// <c>ui.Button(click, icon, label)</c>: a back chevron, search, close and the like. An app with a look of its own
/// draws its own with <see cref="VectorPath.Parse(string, float, FillRule)"/>.
/// </summary>
public static class Icons
{
    private static VectorPath Stroke(string pathData) =>
        VectorPath.Parse(pathData).WithStroke(2f, LineCap.Round, LineJoin.Round);

    /// <summary>A chevron pointing back, previous: left, or right in a window laid out right to left.</summary>
    public static readonly VectorPath Back = Stroke("M15 5l-7 7 7 7").Directional();
    /// <summary>A chevron pointing forward, next, a row that opens more: right, or left right to left.</summary>
    public static readonly VectorPath Forward = Stroke("M9 5l7 7-7 7").Directional();
    /// <summary>A chevron pointing down: expand, a menu below.</summary>
    public static readonly VectorPath ChevronDown = Stroke("M5 9l7 7 7-7");
    /// <summary>A chevron pointing up: collapse.</summary>
    public static readonly VectorPath ChevronUp = Stroke("M5 15l7-7 7 7");
    /// <summary>A magnifying glass.</summary>
    public static readonly VectorPath Search = Stroke("M10.5 4a6.5 6.5 0 1 1 0 13 6.5 6.5 0 0 1 0-13zM20 20l-4.8-4.8");
    /// <summary>An X: close, clear, remove.</summary>
    public static readonly VectorPath Close = Stroke("M6 6l12 12M18 6L6 18");
    /// <summary>A check mark: done, confirmed.</summary>
    public static readonly VectorPath Check = Stroke("M5 12.5l4.5 4.5L19 7.5");
    /// <summary>Two sheets, one over the other: copy.</summary>
    public static readonly VectorPath Copy = Stroke(
        "M11 9h7a2 2 0 0 1 2 2v7a2 2 0 0 1-2 2h-7a2 2 0 0 1-2-2v-7a2 2 0 0 1 2-2zM15 5H7a2 2 0 0 0-2 2v8");
    /// <summary>A plus: add, new.</summary>
    public static readonly VectorPath Plus = Stroke("M12 5v14M5 12h14");
    /// <summary>A minus: remove one, zoom out.</summary>
    public static readonly VectorPath Minus = Stroke("M5 12h14");
    /// <summary>Three lines: a menu, a sidebar.</summary>
    public static readonly VectorPath Menu = Stroke("M4 6h16M4 12h16M4 18h16");
    /// <summary>Three dots in a row: more actions.</summary>
    public static readonly VectorPath More = VectorPath.Parse(
        "M5 10.5a1.5 1.5 0 1 1 0 3 1.5 1.5 0 0 1 0-3z"
        + "M12 10.5a1.5 1.5 0 1 1 0 3 1.5 1.5 0 0 1 0-3z"
        + "M19 10.5a1.5 1.5 0 1 1 0 3 1.5 1.5 0 0 1 0-3z");
}
