namespace GpuCs.Text;

/// <summary>
/// How a stretch of text is set, which a screen reader can say. <see cref="Link"/> is set where it has an address.
/// </summary>
[Flags]
public enum RichMark : byte
{
    /// <summary>Plain text.</summary>
    None = 0,
    Bold = 1,
    Italic = 2,
    Underline = 4,
    Strikethrough = 8,
    /// <summary>Code in a line of text, in the monospace face.</summary>
    Code = 16,
    /// <summary>A link: its address is kept beside the mark.</summary>
    Link = 32,
}
