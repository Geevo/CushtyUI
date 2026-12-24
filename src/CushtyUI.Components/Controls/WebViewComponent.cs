using System.Runtime.CompilerServices;
using CushtyUI.Text;

namespace CushtyUI;

public static partial class UiComponents
{
    /// <summary>
    /// The web page <paramref name="state"/> holds, drawn in the element's place by the system's browser engine
    /// (WebView2 on Windows, WKWebView on macOS, WebKitGTK on Linux): a Tab stop whose keys go to the page while it
    /// has the focus, Tab at the page's end moving on past it. Size it as any box, <c>WebView(_web).Grow()</c>. What
    /// changes in the page (its address, title, loading, history, a message from it) renders again and delivers
    /// <paramref name="changed"/>. Headless, and where the system has no engine, it shows its address and why.
    /// <para>Popups, dialogs with their scrim, shadows and pinned elements are drawn over it as over any
    /// element.</para>
    /// </summary>
    private static Element<TMsg> WebViewCore<TMsg>(
        Ui<TMsg> ui,
        WebViewState state,
        TMsg changed,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(state);
        Theme theme = ui.Theme;
        string name = state.Title.Length > 0 ? state.Title : CushtyWords.WebPage;
        Element<TMsg> view = ui.Box(
                role: Role.Group,
                label: name,
                callerFile: callerFile,
                callerLine: callerLine,
                callerMember: callerMember)
            .Direction(Axis.Column)
            .MinWidth(0)
            .MinHeight(0)
            .Fill(theme.Surface)
            .Focusable();
        if (ui.WebViews is { } host && state.Start(host, theme.IsDark) is { } engine
            && state.Status != WebViewStatus.Unavailable)
        {
            ui.NativeView(view, engine, changed);
            return view.Cursor(state.PageCursor); // the page's own pointer, where the window draws it
        }

        // No engine: a browser app, headless, or none on the system. What would be shown is said instead.
        if (ui.WebViews == null)
        {
            state.NoHost(OperatingSystem.IsBrowser() ? CushtyWords.NoWebViewInBrowser : CushtyWords.NoWebEngine);
        }

        using (ui.Open(view.Center().Gap(4).Pad(16).Clip()))
        {
            if (state.Status == WebViewStatus.Unavailable)
            {
                ui.Text(state.Problem ?? CushtyWords.NoWebEngine).TextAlign(TextAlign.Center);
            }

            if (state.Address.Length > 0)
            {
                ui.Text(state.Address).Muted().Ellipsis(EllipsisAt.Middle).Wrap(false);
            }
        }

        return view;
    }
}
