using CushtyUI.Text;

namespace CushtyUI;

/// <summary>The fonts of every window of the app, changed while it runs.</summary>
public static class AppFonts
{
    /// <summary>The fonts set, or null for those the app started with.</summary>
    internal static UiFontFiles? Chosen { get; private set; }

    /// <summary>Goes up each time the fonts change, for a window to tell.</summary>
    internal static int Version { get; private set; }

    /// <summary>
    /// Sets every window's text in <paramref name="fonts"/>, those open and those opened later. Null goes back to the
    /// fonts the app started with (<c>DesktopOptions.Fonts</c>, or the system's), as does a face left out or one that
    /// isn't there. Where a window's theme has fonts of its own (<c>Theme.Fonts</c>), it keeps them. Call it on the
    /// app's thread, from a command say. In a browser the text keeps the browser's fonts.
    /// </summary>
    public static void Set(UiFontFiles? fonts)
    {
        if (Equals(fonts, Chosen))
        {
            return;
        }

        Chosen = fonts;
        Version++;
    }
}
