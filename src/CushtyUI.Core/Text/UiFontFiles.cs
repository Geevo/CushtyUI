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

    /// <summary>
    /// The fonts looked in, in this order, for the characters a text's own font lacks (Chinese, Japanese, emoji),
    /// before any the system would choose: files or families, <c>["Noto Sans SC", "Fonts/Icons.ttf"]</c>. Bold and
    /// italic text takes a family's own bold and italic. One that isn't there is passed over, and an empty list
    /// leaves out the app's own.
    /// </summary>
    public IReadOnlyList<string>? Fallbacks
    {
        get => _fallbacks.Names;
        init => _fallbacks = new FontNames(value);
    }

    /// <summary>
    /// The same for monospace text, a code editor's say; left out, it looks in <see cref="Fallbacks"/>.
    /// </summary>
    public IReadOnlyList<string>? MonospaceFallbacks
    {
        get => _monospaceFallbacks.Names;
        init => _monospaceFallbacks = new FontNames(value);
    }

    private readonly FontNames _fallbacks;
    private readonly FontNames _monospaceFallbacks;

    // Equal by the names in it: a theme made again with the same fonts then doesn't lay every text out again.
    private readonly struct FontNames(IReadOnlyList<string>? names) : IEquatable<FontNames>
    {
        public IReadOnlyList<string>? Names { get; } = names;

        public bool Equals(FontNames other)
        {
            if (Names is null || other.Names is null || Names.Count != other.Names.Count)
            {
                return Names is null && other.Names is null;
            }

            for (int i = 0; i < Names.Count; i++)
            {
                if (Names[i] != other.Names[i])
                {
                    return false;
                }
            }

            return true;
        }

        public override bool Equals(object? obj) => obj is FontNames other && Equals(other);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            for (int i = 0; i < (Names?.Count ?? 0); i++)
            {
                hash.Add(Names![i]);
            }

            return hash.ToHashCode();
        }
    }
}
