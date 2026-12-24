namespace CushtyUI.Text;

/// <summary>
/// How a stretch of text is set, which a screen reader can say. <see cref="Link"/> is set where it has an address.
/// </summary>
[Flags]
public enum RichMark : byte
{
    /// <summary>Plain text.</summary>
    None = 0,
    /// <summary>In a heavier face.</summary>
    Bold = 1,
    /// <summary>In a leaning face.</summary>
    Italic = 2,
    /// <summary>With a line under it.</summary>
    Underline = 4,
    /// <summary>With a line through it.</summary>
    Strikethrough = 8,
    /// <summary>Code in a line of text, in the monospace face.</summary>
    Code = 16,
    /// <summary>A link: its address is kept beside the mark.</summary>
    Link = 32,
}
