using System.Runtime.CompilerServices;
using GpuCs.Imaging;
using GpuCs.Motion;
using GpuCs.Platform;

namespace GpuCs.UI;

/// <summary>Which end of a title bar a set of caption buttons is for (<see cref="Ui{TMsg}.WindowButtons"/>).</summary>
public enum TitleBarSide : byte { End, Start }

// A title bar the app draws itself, for a window opened with a custom frame (WindowFrame.Custom).
public sealed partial class Ui<TMsg>
{
    /// <summary>
    /// The window has no frame from the system (<c>WindowFrame.Custom</c>): the app draws its own title bar, with
    /// <see cref="TitleBar"/> and <see cref="WindowButtons"/>. Set by the host before each pass.
    /// </summary>
    public bool CustomFrame { get; internal set; }

    /// <summary>
    /// The app's icon (<c>DesktopOptions.Icon</c>), which <see cref="WindowButtons"/> shows where the desktop's title
    /// bars show it; null when the app gave none. Set by the host.
    /// </summary>
    public ImageSource? AppIcon { get; internal set; }

    /// <summary>The window is maximized (its caption button shows restore). Set by the host before each pass.</summary>
    public bool WindowMaximized { get; internal set; }

    /// <summary>
    /// The window is the active one, with the keyboard. <see cref="TitleBar"/> already looks as the desktop's does
    /// while it isn't (libadwaita halves its opacity; Breeze leaves it), so its text needn't dim itself.
    /// Set by the host before each pass; true where the host can't tell.
    /// </summary>
    public bool WindowActive { get; internal set; } = true;

    /// <summary>
    /// A drag out of the window to another app can begin here (<c>UiContext.BeginDragOut</c>), so a page can show
    /// one only where it works. Set by the host before each pass.
    /// </summary>
    public bool CanDragOut { get; internal set; }

    /// <summary>
    /// What the system lets this window do (a Wayland compositor's <c>wm_capabilities</c>), all of it where the system
    /// doesn't say. <see cref="WindowButtons"/> leaves out a minimise or maximise button the window can't use. Set by
    /// the host before each pass.
    /// </summary>
    public WindowCapabilities WindowCapabilities { get; internal set; } = WindowCapabilities.All;

    /// <summary>
    /// How the desktop draws its windows' frames, which <see cref="TitleBar"/> and <see cref="WindowButtons"/> follow:
    /// KWin's Breeze under Plasma, libadwaita's elsewhere (<see cref="FrameStyle.Current"/>). Set by the host.
    /// </summary>
    public FrameStyle FrameStyle { get; internal set; } = FrameStyle.Current;

    /// <summary>The height of <see cref="TitleBar"/>, in logical px: the desktop's own title bar's.</summary>
    public float TitleBarHeight => FrameStyle.TitleBarHeight;

    // Breeze's marks (breezebutton.cpp), in its 20-unit box: drawn at (x + 1, y + 1) with a 1.01 pen, round caps.
    private static readonly VectorPath BreezeClose = BreezeMark("M6 6L14 14M14 6L6 14", LineJoin.Miter);
    private static readonly VectorPath BreezeMaximize = BreezeMark("M5 12L10 7L15 12", LineJoin.Miter);
    private static readonly VectorPath BreezeRestore = BreezeMark("M5 10L10 5L15 10L10 15Z", LineJoin.Round);
    private static readonly VectorPath BreezeMinimize = BreezeMark("M5 8L10 13L15 8", LineJoin.Miter);

    private static VectorPath BreezeMark(string data, LineJoin join)
        => VectorPath.Parse(data, 20).WithStroke(1.01f, LineCap.Round, join);

    // Adwaita's 16 px window-*-symbolic icons as GTK 4.22 draws them, as plain shapes of our own: an X of two 2 px
    // bars corner to corner of the middle 8 px, cut square by it (fitted to a real window's pixels), a 2 px bar along
    // its bottom, a 2 px ring round it, and a 2 px ring round the middle 6 px.
    private static readonly VectorPath AdwaitaClose =
        VectorPath.Parse("M4 4H5.414L12 10.586V12H10.586L4 5.414ZM12 4V5.414L5.414 12H4V10.586L10.586 4Z", 16);
    private static readonly VectorPath AdwaitaMinimize = VectorPath.Parse("M4 10h8v2h-8z", 16);
    private static readonly VectorPath AdwaitaMaximize =
        VectorPath.Parse("M4 4h8v8h-8zM6 6v4h4v-4z", 16, FillRule.EvenOdd);
    private static readonly VectorPath AdwaitaRestore =
        VectorPath.Parse("M5 5h6v6h-6zM7 7v2h2v-2z", 16, FillRule.EvenOdd);

    // GTK's 200 ms ease-out-quad transition on a window control's circle (_window-controls.scss), and libadwaita's
    // 200 ms ease-out on a header bar going to the backdrop (_header-bar.scss): the decays closest to each curve, at
    // most 7% and 9% of the change away from it.
    private static readonly SpringSpec AdwaitaFeedback = SpringSpec.Decay(0.071);
    private static readonly SpringSpec AdwaitaBackdrop = SpringSpec.Decay(0.08);

    /// <summary>
    /// A title bar for a window with a custom frame: a row across the top, as high as the desktop's own
    /// (<see cref="TitleBarHeight"/>), that moves the window when dragged, maximizes or restores it on a double click
    /// and opens the system's window menu on a right click, as the system's own bar does. <c>Begin()</c> it and put the
    /// title, tabs, a search field or menus in it; whatever takes a click of its own (a button, a field, a tab) keeps
    /// it, and the bar does the rest. Start it with <c>WindowButtons(TitleBarSide.Start)</c> and end it with
    /// <see cref="WindowButtons"/>, so the buttons go where the desktop puts them. With the system's frame
    /// (<see cref="CustomFrame"/> false) it is an ordinary row.
    /// </summary>
    /// <example><code>
    /// using (ui.TitleBar().Begin())
    /// {
    ///     ui.WindowButtons(TitleBarSide.Start);
    ///     ui.Text("Notes").Grow().Padding(12, 0);
    ///     ui.WindowButtons();
    /// }
    /// </code></example>
    private Element<TMsg> TitleBarCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> bar = RowCore().FillWidth().Height(TitleBarHeight).AlignItems(Align.Center).WindowDrag();
        // libadwaita shows a header bar's contents at half opacity while the window isn't active; Breeze leaves them.
        if (CustomFrame && FrameStyle.Name == "adwaita")
        {
            bar.Opacity(WindowActive ? 1 : 0.5f).PaintSpring(AdwaitaBackdrop);
        }

        // Windows 11 draws an inactive window's title and caption glyphs lighter, at once: black on the light bar goes
        // to #676767 (measured on a system window, 103 of 255), 57.6% of the way.
        else if (CustomFrame && FrameStyle.Name == "windows" && !WindowActive)
        {
            bar.Opacity(0.576f);
        }

        return bar;
    }

    /// <summary>
    /// The caption buttons the desktop puts at this end of its title bars, in its order and drawn as it draws them:
    /// Breeze's round buttons under Plasma, from KWin's ButtonsOnLeft and ButtonsOnRight; libadwaita's elsewhere,
    /// from the desktop's button layout (close alone at the end on GNOME). Each is named for a screen reader and has a
    /// tooltip. The host does what they say: close asks the app as the system's close button does
    /// (<c>OnCloseRequested</c>). Tab skips them and a click leaves the focus where it was, as with the system's;
    /// Alt+Space opens the window menu. <paramref name="minimize"/> and <paramref name="maximize"/> false leave those
    /// out, for a window that can't, and so does a system that won't (<see cref="WindowCapabilities"/>: a tiling
    /// Wayland compositor that has no minimise). Nothing when the window has the system's frame.
    /// </summary>
    public void WindowButtons(
        TitleBarSide side = TitleBarSide.End, bool minimize = true, bool maximize = true,
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        if (!CustomFrame)
        {
            return;
        }

        minimize &= (WindowCapabilities & WindowCapabilities.Minimize) != 0;
        maximize &= (WindowCapabilities & WindowCapabilities.Maximize) != 0;
        FrameStyle style = FrameStyle;
        WindowPart[] parts = side == TitleBarSide.Start ? style.ButtonsStart : style.ButtonsEnd;
        int shown = 0;
        foreach (WindowPart part in parts)
        {
            if (Wanted(part, minimize, maximize, AppIcon != null))
            {
                shown++;
            }
        }

        if (shown == 0)
        {
            return;
        }

        Source(callerFile, callerLine, callerMember);
        float pad = style.ButtonSidePad;
        // In a bar of the app's own taller than the desktop's, the buttons keep their place in the middle rather than
        // their distance from the top.
        Length barHeight = Items[_stack[_depth - 1]].Layout.Height;
        float extra = barHeight.Kind == SizeKind.Fixed ? MathF.Max(0, barHeight.Value - style.TitleBarHeight) / 2 : 0;
        float top = style.ButtonTopPad + extra;
        Edges padding = side == TitleBarSide.Start ? new Edges(pad, top, 0, 0) : new Edges(0, top, pad, 0);
        string rowKey = side == TitleBarSide.Start ? "gpu-cs.window.start" : "gpu-cs.window.end";
        using (RowCore().Key(rowKey).AlignSelf(Align.Start).Padding(padding).Gap(style.ButtonGap).Begin())
        {
            foreach (WindowPart part in parts)
            {
                if (!Wanted(part, minimize, maximize, AppIcon != null))
                {
                    continue;
                }

                if (part == WindowPart.Menu)
                {
                    MenuButton(style);
                }
                else if (style.Name == "breeze")
                {
                    BreezeButton(part, style);
                }
                else if (style.Name == "windows")
                {
                    WindowsButton(part, style);
                }
                else
                {
                    AdwaitaButton(part, style);
                }
            }
        }
    }

    private static bool Wanted(WindowPart part, bool minimize, bool maximize, bool icon) => part switch
    {
        WindowPart.Close => true,
        WindowPart.Minimize => minimize,
        WindowPart.Maximize => maximize,
        WindowPart.Menu => icon,
        _ => false,
    };

    // Windows 11's caption glyphs (Segoe Fluent Icons' ChromeMinimize, ChromeMaximize, ChromeRestore, ChromeClose) as
    // plain shapes of our own in their 10 px box, 1 px lines.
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

    // Windows 11: a flat button of the title bar's width, 46 x 32, its glyph 10 px in the middle in the text colour.
    // The pointer shades it a few per cent towards the text; close goes red (#C42B1C) with a white glyph. DWM changes
    // them at once.
    private void WindowsButton(WindowPart part, FrameStyle style)
    {
        float buttonWidth = style.ButtonBoxWidth, buttonHeight = style.ButtonSize;
        bool close = part == WindowPart.Close;
        VectorPath glyph = part switch
        {
            WindowPart.Minimize => WindowsMinimize,
            WindowPart.Maximize => WindowMaximized ? WindowsRestore : WindowsMaximize,
            _ => WindowsClose,
        };
        ColorF text = Theme.Text;
        ColorF red = new(0xC4 / 255f, 0x2B / 255f, 0x1C / 255f);
        float glyphX = (buttonWidth - 10) / 2;
        float glyphY = (buttonHeight - 10) / 2;
        Element<TMsg> button = CaptionButton(part, buttonWidth, buttonHeight).InstantFeedback();
        // Measured on a system window (msinfo32, light): the bar F3F3F3, hovered E9E9E9, 4.1% black; dark is 6%
        // white.
        float hover = Theme.IsDark ? 0.06f : 0.041f;
        button.Fill(ColorF.Transparent)
            .HoverFill(close ? red : text.WithAlpha(text.A * hover))
            .PressedFill(close ? red.WithAlpha(0.9f) : text.WithAlpha(text.A * hover * 0.7f));
        using (button.Begin())
        {
            Icon(glyph).Key(1).Size(10, 10).Absolute(glyphX, glyphY).TextColor(text).Role(Role.Decoration);
            if (close)
            {
                Icon(glyph).Key(2).Size(10, 10).Absolute(glyphX, glyphY).TextColor(ColorF.White)
                    .InstantFeedback().ShowOnHover().Role(Role.Decoration);
            }
        }
    }

    private Element<TMsg> CaptionButton(WindowPart part, float size) => CaptionButton(part, size, size);

    private Element<TMsg> CaptionButton(WindowPart part, float width, float size)
    {
        (string label, string key) = part switch
        {
            WindowPart.Minimize => ("Minimize", "gpu-cs.window.minimize"),
            WindowPart.Maximize => WindowMaximized ? (
                "Restore", "gpu-cs.window.maximize") : ("Maximize", "gpu-cs.window.maximize"),
            WindowPart.Menu => ("Window menu", "gpu-cs.window.menu"),
            _ => ("Close", "gpu-cs.window.close"),
        };
        Element<TMsg> button = BoxCore().Key(key).Size(width, size)
            .OnClick(default).TabIndex(-1).KeepsFocus().Role(Role.Button).Label(label).Tooltip(label);
        Items[button.Index].WindowPart = part;
        return button;
    }

    // Breeze's menu button (breezebutton.cpp): the app's icon filling the button, with no circle under the pointer.
    private void MenuButton(FrameStyle style)
    {
        float size = style.ButtonSize;
        using (CaptionButton(WindowPart.Menu, size).InstantFeedback().Begin())
        {
            Image(AppIcon!).Key(1).Size(size, size).Absolute(0, 0).Role(Role.Decoration);
        }
    }

    // Breeze (breezebutton.cpp): the mark in the title's colour; under the pointer a circle 18/20 of the button in that
    // colour with the mark in the bar's, close's circle red lightened 150%; pressed, the circle 30% of the way from the
    // bar's colour to the title's, close's red darkened 200%. KWin changes them at once, with no animation.
    private void BreezeButton(WindowPart part, FrameStyle style)
    {
        float size = style.ButtonSize, unit = size / 20;
        bool close = part == WindowPart.Close;
        VectorPath mark = part switch
        {
            WindowPart.Minimize => BreezeMinimize,
            WindowPart.Maximize => WindowMaximized ? BreezeRestore : BreezeMaximize,
            _ => BreezeClose,
        };
        if (unit < 1)
        {
            mark = mark.WithStroke(1.01f / unit, LineCap.Round, mark.Stroke.Join);
        }

        // Breeze's colour schemes keep the title's colour while the window isn't active.
        ColorF text = Theme.Text, bar = Theme.Background;
        ColorF red = style.CloseColor;
        bool redAtRest = close && style.CloseAlwaysRed;
        // Hovered, the close button lightens its red while the window is active; the others take the text colour.
        ColorF hover = text;
        if (close)
        {
            hover = WindowActive ? FrameStyle.QtLighter(red, 1.5f) : red;
        }

        using (CaptionButton(part, size).InstantFeedback().Begin())
        {
            Icon(mark).Key(1).Size(size, size).Absolute(0, 0).TextColor(text).Role(Role.Decoration);
            BoxCore().Key(2).Size(18 * unit, 18 * unit).Absolute(unit, unit).Radius(9 * unit).SharesHover()
                .InstantFeedback().Fill(redAtRest ? red : ColorF.Transparent)
                .HoverFill(hover)
                .PressedFill(close ? FrameStyle.QtLighter(red, 0.5f) : bar.Mix(text, 0.3f)).Role(Role.Decoration);
            Element<TMsg> over = Icon(mark).Key(3).Size(size, size).Absolute(0, 0).TextColor(bar).InstantFeedback()
                .Role(Role.Decoration);
            if (!redAtRest)
            {
                over.ShowOnHover();
            }
        }
    }

    // libadwaita (_window-controls.scss): a 34 px button with a 24 px circle of the bar's text colour at 10%, 15%
    // hovered and 30% pressed, fading over 200 ms, and a 16 px icon in the middle.
    private void AdwaitaButton(WindowPart part, FrameStyle style)
    {
        float size = style.ButtonSize;
        VectorPath icon = part switch
        {
            WindowPart.Minimize => AdwaitaMinimize,
            WindowPart.Maximize => WindowMaximized ? AdwaitaRestore : AdwaitaMaximize,
            _ => AdwaitaClose,
        };
        ColorF text = Theme.Text;
        using (CaptionButton(part, size).Begin())
        {
            BoxCore().Key(1).Size(24, 24).Absolute((size - 24) / 2, (size - 24) / 2).Radius(12).SharesHover()
                .PaintSpring(AdwaitaFeedback).Fill(text.WithAlpha(text.A * 0.10f))
                .HoverFill(text.WithAlpha(text.A * 0.15f)).PressedFill(text.WithAlpha(text.A * 0.30f))
                .Role(Role.Decoration);
            Icon(icon).Key(2).Size(16, 16).Absolute((size - 16) / 2, (size - 16) / 2).TextColor(text)
                .Role(Role.Decoration);
        }
    }
}
