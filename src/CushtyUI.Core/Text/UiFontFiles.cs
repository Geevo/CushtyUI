namespace CushtyUI.Text;

/// <summary>
/// The faces an app's text is set in: the app's own from the start (<c>DesktopOptions.Fonts</c>), or a theme's,
/// changed while the app runs (<c>Theme.Fonts</c>). Each is a file the app ships (<c>"Fonts/Inter.ttf"</c>) or the
/// name of a family installed on the system (<c>"Georgia"</c>). One left out, or that isn't there, is the system's,
/// or for a theme the app's own.
/// </summary>
public sealed record UiFontFiles
{
    /// <summary>
    /// The upright face, <see cref="FontId.Regular"/>. Where it names a family, the bold and italics left out are that
    /// family's.
    /// </summary>
    public string? Regular { get; init; }

    /// <summary>
    /// What <c>Bold()</c> draws, <see cref="FontId.Bold"/>: any heavier weight, a semibold say.
    /// </summary>
    public string? Bold { get; init; }

    /// <summary>The leaning face, <see cref="FontId.Italic"/>.</summary>
    public string? Italic { get; init; }

    /// <summary>The heavier face leaning, <see cref="FontId.BoldItalic"/>.</summary>
    public string? BoldItalic { get; init; }

    /// <summary>
    /// The regular and italic faces' weight where they are a variable font (440 for Inter, say), held
    /// within the font's range; 0 is the font's own. The bold may then be the same file at <see cref="BoldWeight"/>.
    /// </summary>
    public float Weight { get; init; }

    /// <summary>The bold and bold italic faces' weight where they are a variable font; 0 is the font's own.</summary>
    public float BoldWeight { get; init; }

    /// <summary>The monospace face, id 4 (<see cref="FontId.Monospace"/>), or family, with all its styles.</summary>
    public string? Monospace { get; init; }

    /// <summary>
    /// The monospace family's bold, id 5 (<see cref="FontId.MonospaceBold"/>), where its file isn't named as the
    /// regular's is (<c>-Bold</c> for <c>-Regular</c>), or is a medium or semibold; left out, it's found by that name.
    /// </summary>
    public string? MonospaceBold { get; init; }

    /// <summary>The monospace family's italic, id 6, as <see cref="MonospaceBold"/> is found.</summary>
    public string? MonospaceItalic { get; init; }

    /// <summary>The monospace family's bold italic, id 7, as <see cref="MonospaceBold"/> is found.</summary>
    public string? MonospaceBoldItalic { get; init; }
}
