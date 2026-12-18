using GpuCs.Platform;
using GpuCs.UI;

namespace GpuCs.Hosting;

/// <summary>
/// The size a window opens at when it follows its content (<see cref="WindowOptions.SizeToContent"/>): laid out once
/// at the size it was asked for, then measured, within its min and max sizes and its screen's work area.
/// </summary>
internal static class WindowFit
{
    /// <summary>
    /// The size, in logical px, the window's content asks for, or null where it follows none; the views laid out at
    /// it. <paramref name="layOut"/> lays them out at a size, as a resize does.
    /// </summary>
    public static (int Width, int Height)? Fit(
        AppWindow handle, UiContext ui, ScreenInfo screen, Action<int, int> layOut)
    {
        WindowOptions options = handle.Options;
        if (options.SizeToContent == SizeToContent.None
            || handle.App.ContentSize(ui) is not { } content)
        {
            return null;
        }

        bool fitsWidth = options.SizeToContent is SizeToContent.Width or SizeToContent.WidthAndHeight;
        bool fitsHeight = options.SizeToContent is SizeToContent.Height or SizeToContent.WidthAndHeight;
        int width = (int)MathF.Round(ui.Width), height = (int)MathF.Round(ui.Height);
        if (fitsWidth)
        {
            int roomX = screen.WorkArea?.Width ?? 0;
            width = Within((int)MathF.Ceiling(content.X), options.MinWidth, options.MaxWidth, roomX, width);
            if (fitsHeight && width != (int)MathF.Round(ui.Width))
            {
                // Text wraps at the width: as high as it is there.
                layOut(width, height);
                content = handle.App.ContentSize(ui) ?? content;
            }
        }

        if (fitsHeight)
        {
            int roomY = screen.WorkArea?.Height ?? 0;
            height = Within((int)MathF.Ceiling(content.Y), options.MinHeight, options.MaxHeight, roomY, height);
        }

        return (width, height);
    }

    // A side's length within its min and max and the room the screen has; what it was asked for when the content
    // measures nothing (all of it scrolls).
    private static int Within(int length, int min, int max, int room, int asked)
    {
        if (length <= 0)
        {
            return asked;
        }

        if (max > 0)
        {
            length = Math.Min(length, max);
        }

        if (room > 0)
        {
            length = Math.Min(length, room);
        }

        return Math.Max(length, min);
    }
}
