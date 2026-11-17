using System.Runtime.CompilerServices;
using GpuCs.Imaging;

namespace GpuCs.UI;

// A title bar the app draws itself, for a window opened with a custom frame (WindowFrame.Custom).
public sealed partial class Ui<TMsg>
{
    /// <summary>
    /// The window has no frame from the system (<c>WindowFrame.Custom</c>): the app draws its own title bar, with
    /// <see cref="TitleBar"/> and <see cref="WindowButtons"/>. Set by the host before each pass.
    /// </summary>
    public bool CustomFrame { get; internal set; }

    /// <summary>The window is maximized (its caption button shows restore). Set by the host before each pass.</summary>
    public bool WindowMaximized { get; internal set; }

    /// <summary>
    /// The window is the active one, with the keyboard. A title bar dims its text while it isn't, as the system's
    /// does. Set by the host before each pass; true where the host can't tell.
    /// </summary>
    public bool WindowActive { get; internal set; } = true;

    /// <summary>The height of <see cref="TitleBar"/> and its caption buttons, in logical px.</summary>
    public const float TitleBarHeight = 36;

    private const float CaptionButtonWidth = 46;

    private static readonly VectorPath s_minimize = VectorPath.Parse("M7 12h10").WithStroke(1.25f, LineCap.Butt, LineJoin.Miter);
    private static readonly VectorPath s_maximize = VectorPath.Parse("M7 7h10v10h-10z").WithStroke(1.25f, LineCap.Butt, LineJoin.Miter);
    private static readonly VectorPath s_restore =
        VectorPath.Parse("M7 9h8v8h-8zM9 9v-2h8v8h-2").WithStroke(1.25f, LineCap.Butt, LineJoin.Miter);
    private static readonly VectorPath s_captionClose = VectorPath.Parse("M7 7l10 10M17 7l-10 10").WithStroke(1.25f, LineCap.Butt, LineJoin.Miter);

    /// <summary>
    /// A title bar for a window with a custom frame: a row across the top, <see cref="TitleBarHeight"/> high, that moves
    /// the window when dragged, maximizes or restores it on a double click and opens the system's window menu on a
    /// right click, as the system's own bar does. <c>Begin()</c> it and put the title, tabs, a search field or menus in
    /// it; whatever takes a click of its own (a button, a field, a tab) keeps it, and the bar does the rest. End it with
    /// <see cref="WindowButtons"/>. With the system's frame (<see cref="CustomFrame"/> false) it is an ordinary row.
    /// </summary>
    /// <example><code>
    /// using (ui.TitleBar().Begin())
    /// {
    ///     ui.Text("Notes").Grow().Padding(12, 0);
    ///     ui.WindowButtons();
    /// }
    /// </code></example>
    public Element<TMsg> TitleBar([CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return Row().FillWidth().Height(TitleBarHeight).AlignItems(Align.Center).WindowDrag();
    }

    /// <summary>
    /// Minimize, maximize (restore while maximized) and close buttons, as the system draws at the end of its title
    /// bar, each <see cref="TitleBarHeight"/> high, named for a screen reader and with a tooltip. The host does what
    /// they say: close asks the app as the system's close button does (<c>OnCloseRequested</c>). Tab skips them and a click
    /// leaves the focus where it was, as with the system's; Alt+Space opens the window menu. Nothing when the window has the system's frame.
    /// </summary>
    public void WindowButtons(bool minimize = true, bool maximize = true, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        if (!CustomFrame) return;
        Source(callerFile, callerLine, callerMember);
        if (minimize) CaptionButton(WindowPart.Minimize, s_minimize, "Minimize", "gpu-cs.window.minimize");
        if (maximize)
            CaptionButton(WindowPart.Maximize, WindowMaximized ? s_restore : s_maximize, WindowMaximized ? "Restore" : "Maximize", "gpu-cs.window.maximize");
        CaptionButton(WindowPart.Close, s_captionClose, "Close", "gpu-cs.window.close");
    }

    private void CaptionButton(WindowPart part, VectorPath icon, string label, string key)
    {
        bool close = part == WindowPart.Close;
        Element<TMsg> button = Box().Key(key).Size(CaptionButtonWidth, TitleBarHeight).Center()
            .HoverFill(close ? Theme.ErrorFill : Theme.Hover).PressedFill(close ? Theme.ErrorFill with { A = 0.8f } : Theme.Pressed)
            .OnClick(default!).TabIndex(-1).KeepsFocus().Role(UI.Role.Button).Label(label).Tooltip(label);
        Items[button.Index].WindowPart = part;
        using (button.Begin())
        {
            Icon(icon).Size(16, 16).TextColor(WindowActive ? Theme.Text : Theme.MutedText);
            // On close's red the glyph goes white: a second one over the first, shown while the button is hovered.
            if (close)
                Icon(icon).Size(16, 16).Absolute((CaptionButtonWidth - 16) / 2, (TitleBarHeight - 16) / 2).TextColor(Theme.OnAccent).ShowOnHover()
                    .Role(UI.Role.Decoration);
        }
    }
}
