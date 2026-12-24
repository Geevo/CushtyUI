namespace CushtyUI.Imaging;

/// <summary>How an image fills its element.</summary>
public enum ImageFit : byte
{
    /// <summary>As large as fits, keeping its aspect ratio, centred (letterboxed). The default.</summary>
    Contain,
    /// <summary>Covers the whole element, keeping its aspect ratio, centred; what overflows is cropped.</summary>
    Cover,
    /// <summary>Stretched to the element's size.</summary>
    Fill,
    /// <summary>At its natural size, centred; cropped to the element.</summary>
    None,
}
