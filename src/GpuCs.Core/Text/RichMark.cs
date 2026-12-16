namespace GpuCs.Text;

/// <summary>
/// How a stretch of text is set, which a screen reader can say. <see cref="Link"/> is set where it has an address.
/// </summary>
[Flags]
public enum RichMark : byte { None = 0, Bold = 1, Italic = 2, Underline = 4, Strikethrough = 8, Code = 16, Link = 32 }
