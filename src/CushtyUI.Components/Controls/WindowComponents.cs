using System.Runtime.CompilerServices;
using CushtyUI.Imaging;
using CushtyUI.Motion;
using CushtyUI.Platform;

namespace CushtyUI;

public static partial class UiComponents
{
    // Breeze's marks (breezebutton.cpp), in its 20-unit box: drawn at (x + 1, y + 1) with a 1.01 pen, round caps.
    private static readonly VectorPath BreezeClose = BreezeMark("M6 6L14 14M14 6L6 14", LineJoin.Miter);
    private static readonly VectorPath BreezeMaximize = BreezeMark("M5 12L10 7L15 12", LineJoin.Miter);
    private static readonly VectorPath BreezeRestore = BreezeMark("M5 10L10 5L15 10L10 15Z", LineJoin.Round);
    private static readonly VectorPath BreezeMinimize = BreezeMark("M5 8L10 13L15 8", LineJoin.Miter);

    private static VectorPath BreezeMark(string data, LineJoin join) =>
        VectorPath.Parse(data, 20).WithStroke(1.01f, LineCap.Round, join);

    // Adwaita's 16 px window-*-symbolic icons as GTK 4.22 draws them, as plain shapes of our own.
    private static readonly VectorPath AdwaitaClose =
        VectorPath.Parse("M4 4H5.414L12 10.586V12H10.586L4 5.414ZM12 4V5.414L5.414 12H4V10.586L10.586 4Z", 16);
    private static readonly VectorPath AdwaitaMinimize = VectorPath.Parse("M4 10h8v2h-8z", 16);
    private static readonly VectorPath AdwaitaMaximize =
        VectorPath.Parse("M4 4h8v8h-8zM6 6v4h4v-4z", 16, FillRule.EvenOdd);
    private static readonly VectorPath AdwaitaRestore =
        VectorPath.Parse("M5 5h6v6h-6zM7 7v2h2v-2z", 16, FillRule.EvenOdd);

    // Windows 11's caption glyphs (Segoe Fluent Icons) in their 10 px box, 1 px lines.
    private static readonly VectorPath WindowsMinimize =
        VectorPath.Parse("M0 4.5H10", 10).WithStroke(1, LineCap.Butt, LineJoin.Miter);
    private static readonly VectorPath WindowsMaximize =
        VectorPath.Parse("M1.5 .5H8.5Q9.5 .5 9.5 1.5V8.5Q9.5 9.5 8.5 9.5H1.5Q.5 9.5 .5 8.5V1.5Q.5 .5 1.5 .5Z", 10)
            .WithStroke(1, LineCap.Butt, LineJoin.Round);
    private static readonly VectorPath WindowsRestore =
        VectorPath.Parse(
            "M2.5 2.5V1.5Q2.5 .5 3.5 .5H8.5Q9.5 .5 9.5 1.5V6.5Q9.5 7.5 8.5 7.5H7.5M1.5 2.5H6.5Q7.5 2.5 7.5 3.5V8.5" +
            "Q7.5 9.5 6.5 9.5H1.5Q.5 9.5 .5 8.5V3.5Q.5 2.5 1.5 2.5Z", 10)
            .WithStroke(1, LineCap.Butt, LineJoin.Round);
    private static readonly VectorPath WindowsClose =
        VectorPath.Parse("M0 0L10 10M10 0L0 10", 10).WithStroke(1, LineCap.Butt, LineJoin.Miter);

    // GTK's 200 ms ease-out-quad transition on a window control's circle, and libadwaita's backdrop decay.
    // The room a Mac's close, minimise and zoom buttons take at the start of a title bar, logical px: the zoom button
    // ends 68 pt from the window's edge, so this much after the bar's own padding covers them.
    private const float MacTrafficLights = 68;

    private static readonly SpringSpec AdwaitaFeedback = SpringSpec.Decay(0.071);
    private static readonly SpringSpec AdwaitaBackdrop = SpringSpec.Decay(0.08);

    /// <summary>
    /// A title bar for a window with a custom frame: a row across the top, as high as the desktop's own
    /// (<see cref="Ui{TMsg}.TitleBarHeight"/>), that moves the window when dragged, maximizes or restores it on a
    /// double click and opens the system's window menu on a right click.
    /// </summary>
    private static Element<TMsg> TitleBarCore<TMsg>(
        Ui<TMsg> ui,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        Element<TMsg> bar = ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Row)
            .FillWidth()
            .Height(ui.TitleBarHeight)
            .AlignItems(Align.Center)
            .WindowDrag();
        // libadwaita shows a header bar's contents at half opacity while the window isn't active; Breeze leaves them.
        if (ui.CustomFrame && ui.FrameStyle.Name == "adwaita")
        {
            bar.Opacity(ui.WindowActive ? 1 : 0.5f).PaintSpring(AdwaitaBackdrop);
        }
        else if (ui.CustomFrame && ui.FrameStyle.Name == "windows" && !ui.WindowActive)
        {
            bar.Opacity(0.576f);
        }

        return bar;
    }

    /// <summary>
    /// The caption buttons the desktop puts at this end of its title bars, in its order and drawn as it draws them.
    /// Nothing when the window has the system's frame. A Mac's are the system's own (the traffic lights), at the
    /// start: there this leaves them their room, and draws none.
    /// </summary>
    public static void WindowButtons<TMsg>(
        this Ui<TMsg> ui,
        TitleBarSide side = TitleBarSide.End,
        bool minimize = true,
        bool maximize = true,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        if (!ui.CustomFrame)
        {
            return;
        }

        if (OperatingSystem.IsMacOS() && ui.FrameStyle.Name == "macos")
        {
            if (side == TitleBarSide.Start)
            {
                ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
                    .Width(MacTrafficLights)
                    .Role(Role.Decoration);
            }

            return;
        }

        minimize &= (ui.WindowCapabilities & WindowCapabilities.Minimize) != 0;
        maximize &= (ui.WindowCapabilities & WindowCapabilities.Maximize) != 0;
        FrameStyle style = ui.FrameStyle;
        WindowPart[] parts = side == TitleBarSide.Start ? style.ButtonsStart : style.ButtonsEnd;
        int shown = 0;
        foreach (WindowPart part in parts)
        {
            if (WantedWindowPart(part, minimize, maximize, ui.AppIcon != null))
            {
                shown++;
            }
        }

        if (shown == 0)
        {
            return;
        }

        float pad = style.ButtonSidePad;
        float? barHeight = ui.Parent.FixedHeight;
        float extra = barHeight is { } fixedHeight ? MathF.Max(0, fixedHeight - style.TitleBarHeight) / 2 : 0;
        float top = style.ButtonTopPad + extra;
        // Windows' buttons run the bar's whole height, from the window's top edge, in a taller bar too; the round ones
        // of Adwaita and Breeze stay their size, centred in it.
        float windowsHeight = style.ButtonSize;
        if (style.Name == "windows" && barHeight is { } windowsBar && windowsBar > style.ButtonSize)
        {
            windowsHeight = windowsBar;
            top = style.ButtonTopPad;
        }

        Edges padding = side == TitleBarSide.Start ? new Edges(pad, top, 0, 0) : new Edges(0, top, pad, 0);
        string rowKey = side == TitleBarSide.Start ? "cushtyui.window.start" : "cushtyui.window.end";
        using (ui.Row(id: rowKey, callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .AlignSelf(Align.Start)
            .Pad(padding)
            .Gap(style.ButtonGap))
        {
            foreach (WindowPart part in parts)
            {
                if (!WantedWindowPart(part, minimize, maximize, ui.AppIcon != null))
                {
                    continue;
                }

                if (part == WindowPart.Menu)
                {
                    MenuCaptionButton(ui, style);
                }
                else if (style.Name == "breeze")
                {
                    BreezeCaptionButton(ui, part, style);
                }
                else if (style.Name == "windows")
                {
                    WindowsCaptionButton(ui, part, style, windowsHeight);
                }
                else
                {
                    AdwaitaCaptionButton(ui, part, style);
                }
            }
        }
    }

    private static bool WantedWindowPart(WindowPart part, bool minimize, bool maximize, bool hasIcon) => part switch
    {
        WindowPart.Close => true,
        WindowPart.Minimize => minimize,
        WindowPart.Maximize => maximize,
        WindowPart.Menu => hasIcon,
        _ => false,
    };

    private static Element<TMsg> CaptionButton<TMsg>(Ui<TMsg> ui, WindowPart part, float size) where TMsg : struct =>
        CaptionButton(ui, part, size, size);

    private static Element<TMsg> CaptionButton<TMsg>(Ui<TMsg> ui, WindowPart part, float width, float size)
        where TMsg : struct
    {
        (string label, string key) = part switch
        {
            WindowPart.Minimize => (CushtyWords.Minimize, "cushtyui.window.minimize"),
            WindowPart.Maximize => ui.WindowMaximized
                ? (CushtyWords.Restore, "cushtyui.window.maximize")
                : (CushtyWords.Maximize, "cushtyui.window.maximize"),
            WindowPart.Menu => (CushtyWords.WindowMenu, "cushtyui.window.menu"),
            _ => (CushtyWords.Close, "cushtyui.window.close"),
        };
        return ui.Box(id: key, role: Role.Button)
            .Size(width, size)
            .OnClick(default)
            .TabIndex(-1)
            .KeepsFocus()
            .Tooltip(label)
            .WindowCaption(part);
    }

    private static void WindowsCaptionButton<TMsg>(Ui<TMsg> ui, WindowPart part, FrameStyle style, float buttonHeight)
        where TMsg : struct
    {
        float buttonWidth = style.ButtonBoxWidth;
        bool close = part == WindowPart.Close;
        VectorPath glyph = part switch
        {
            WindowPart.Minimize => WindowsMinimize,
            WindowPart.Maximize => ui.WindowMaximized ? WindowsRestore : WindowsMaximize,
            _ => WindowsClose,
        };
        ColorF text = ui.Theme.Text;
        ColorF red = new(0xC4 / 255f, 0x2B / 255f, 0x1C / 255f);
        float glyphX = (buttonWidth - 10) / 2;
        float glyphY = (buttonHeight - 10) / 2;
        Element<TMsg> button = CaptionButton(ui, part, buttonWidth, buttonHeight).InstantFeedback();
        float hover = ui.Theme.IsDark ? 0.06f : 0.041f;
        button.Fill(ColorF.Transparent);
        if (!close)
        {
            button.HoverFill(text.WithAlpha(text.A * hover)).PressedFill(text.WithAlpha(text.A * hover * 0.7f));
        }

        using (ui.Open(button))
        {
            ui.Icon(glyph, id: 1).Size(10, 10).Absolute(glyphX, glyphY).TextColor(text).Role(Role.Decoration);
            if (close)
            {
                // The red shows with the white cross, on hover and when the focus is on the button.
                ui.Box(id: 3).Size(buttonWidth, buttonHeight).Absolute(0, 0).SharesHover().InstantFeedback()
                    .Fill(red).PressedFill(red.WithAlpha(0.9f)).ShowOnHover().Role(Role.Decoration);
                ui.Icon(glyph, id: 2).Size(10, 10).Absolute(glyphX, glyphY).TextColor(ColorF.White)
                    .InstantFeedback().ShowOnHover().Role(Role.Decoration);
            }
        }
    }

    private static void MenuCaptionButton<TMsg>(Ui<TMsg> ui, FrameStyle style) where TMsg : struct
    {
        float size = style.ButtonSize;
        using (ui.Open(CaptionButton(ui, WindowPart.Menu, size).InstantFeedback()))
        {
            ui.Image(ui.AppIcon!, id: 1).Size(size, size).Absolute(0, 0).Role(Role.Decoration);
        }
    }

    private static void BreezeCaptionButton<TMsg>(Ui<TMsg> ui, WindowPart part, FrameStyle style) where TMsg : struct
    {
        float size = style.ButtonSize;
        float unit = size / 20;
        bool close = part == WindowPart.Close;
        VectorPath mark = part switch
        {
            WindowPart.Minimize => BreezeMinimize,
            WindowPart.Maximize => ui.WindowMaximized ? BreezeRestore : BreezeMaximize,
            _ => BreezeClose,
        };
        if (unit < 1)
        {
            mark = mark.WithStroke(1.01f / unit, LineCap.Round, mark.Stroke.Join);
        }

        ColorF text = ui.Theme.Text;
        ColorF bar = ui.Theme.Background;
        ColorF red = style.CloseColor;
        bool redAtRest = close && style.CloseAlwaysRed;
        ColorF hover = text;
        if (close)
        {
            hover = ui.WindowActive ? FrameStyle.QtLighter(red, 1.5f) : red;
        }

        using (ui.Open(CaptionButton(ui, part, size).InstantFeedback()))
        {
            ui.Icon(mark, id: 1).Size(size, size).Absolute(0, 0).TextColor(text).Role(Role.Decoration);
            Element<TMsg> disc = ui.Box(id: 2).Size(18 * unit, 18 * unit).Absolute(unit, unit).Radius(9 * unit)
                .SharesHover().InstantFeedback().Fill(redAtRest ? red : hover)
                .HoverFill(hover)
                .PressedFill(close ? FrameStyle.QtLighter(red, 0.5f) : bar.Mix(text, 0.3f)).Role(Role.Decoration);
            Element<TMsg> over = ui.Icon(mark, id: 3).Size(size, size).Absolute(0, 0).TextColor(bar)
                .InstantFeedback().Role(Role.Decoration);
            if (!redAtRest)
            {
                disc.ShowOnHover();
                over.ShowOnHover();
            }
        }
    }

    private static void AdwaitaCaptionButton<TMsg>(Ui<TMsg> ui, WindowPart part, FrameStyle style) where TMsg : struct
    {
        float size = style.ButtonSize;
        VectorPath icon = part switch
        {
            WindowPart.Minimize => AdwaitaMinimize,
            WindowPart.Maximize => ui.WindowMaximized ? AdwaitaRestore : AdwaitaMaximize,
            _ => AdwaitaClose,
        };
        ColorF text = ui.Theme.Text;
        using (ui.Open(CaptionButton(ui, part, size)))
        {
            ui.Box(id: 1).Size(24, 24).Absolute((size - 24) / 2, (size - 24) / 2).Radius(12).SharesHover()
                .PaintSpring(AdwaitaFeedback).Fill(text.WithAlpha(text.A * 0.10f))
                .HoverFill(text.WithAlpha(text.A * 0.15f)).PressedFill(text.WithAlpha(text.A * 0.30f))
                .Role(Role.Decoration);
            ui.Icon(icon, id: 2).Size(16, 16).Absolute((size - 16) / 2, (size - 16) / 2).TextColor(text)
                .Role(Role.Decoration);
        }
    }
}
