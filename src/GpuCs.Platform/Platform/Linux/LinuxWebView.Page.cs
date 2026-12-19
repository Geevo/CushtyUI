using System.Runtime.InteropServices;
using System.Text;

namespace GpuCs.Platform.Linux;

// What a page may do, and the bridge between it and the app: each navigation and new window asked of the app on its
// thread (the engine's request held till it answers), messages both ways, scripts, and the settings a view is made
// with.
internal sealed unsafe partial class LinuxWebView
{
    // The page's side of the message bridge: gpucs.postMessage(text) and gpucs's message events, over WebKit's script
    // message handler named gpucs. What the app sends is delivered by __gpucs, which the page can't replace.
    private const string Bridge = """
        (() => {
          const handlers = window.webkit && window.webkit.messageHandlers;
          const host = handlers && handlers.gpucs;
          if (!host || window.gpucs) return;
          const target = new EventTarget();
          const gpucs = {
            postMessage: text => host.postMessage(String(text)),
            addEventListener: (type, listener) => target.addEventListener(type, listener),
            removeEventListener: (type, listener) => target.removeEventListener(type, listener),
            onmessage: null,
          };
          const deliver = data => {
            const message = new MessageEvent('message', { data });
            target.dispatchEvent(message);
            if (typeof gpucs.onmessage === 'function') gpucs.onmessage(message);
          };
          Object.defineProperty(window, 'gpucs', { value: Object.freeze(gpucs) });
          Object.defineProperty(window, '__gpucs', { value: deliver });
        })();
        """;

    // ---- Made with the view, on the toolkit's thread -------------------------

    private void SetUp()
    {
        nint webkit = WebKitGtk.WebKit;
        nint settings = ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(webkit, "webkit_web_view_get_settings"))(
            _view);
        ((delegate* unmanaged<nint, int, void>)WebKitGtk.Export(webkit, "webkit_settings_set_enable_javascript"))(
            settings, _settings.Scripts ? 1 : 0);
        ((delegate* unmanaged<nint, int, void>)WebKitGtk.Export(webkit, "webkit_settings_set_enable_developer_extras"))(
            settings, _settings.DevTools ? 1 : 0);
        if (_settings.UserAgent is { } agent)
        {
            fixed (byte* text = Utf8(agent))
            {
                ((delegate* unmanaged<nint, byte*, void>)WebKitGtk.Export(webkit, "webkit_settings_set_user_agent"))(
                    settings, text);
            }
        }

        if (!_settings.ContextMenu)
        {
            Connect(_view, "context-menu", (nint)(delegate* unmanaged<nint, nint, int>)&NoContextMenu);
        }

        Connect(_view, "decide-policy", (nint)(delegate* unmanaged<nint, nint, int, nint, int>)&DecidePolicy);
        Connect(_view, "create", (nint)(delegate* unmanaged<nint, nint, nint, nint>)&Create);
        nint manager = ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(
            webkit, "webkit_web_view_get_user_content_manager"))(_view);
        fixed (byte* name = "gpucs\0"u8)
        {
            nint register = WebKitGtk.Export(webkit, "webkit_user_content_manager_register_script_message_handler");
            if (WebKitGtk.GtkVersion == 4)
            {
                ((delegate* unmanaged<nint, byte*, byte*, int>)register)(manager, name, null); // and its world
            }
            else
            {
                ((delegate* unmanaged<nint, byte*, int>)register)(manager, name);
            }
        }

        Connect(manager, "script-message-received::gpucs",
            (nint)(delegate* unmanaged<nint, nint, nint, void>)&MessageFromPage);
        AddScript(manager, Bridge);
        if (_settings.StartScript is { } start)
        {
            AddScript(manager, start);
        }
    }

    // A script run in the top frame before the page's own, each page.
    private static void AddScript(nint manager, string source)
    {
        const int TopFrame = 1, AtStart = 0;
        nint webkit = WebKitGtk.WebKit;
        fixed (byte* text = Utf8(source))
        {
            nint script = ((delegate* unmanaged<byte*, int, int, nint, nint, nint>)WebKitGtk.Export(
                webkit, "webkit_user_script_new"))(text, TopFrame, AtStart, 0, 0);
            ((delegate* unmanaged<nint, nint, void>)WebKitGtk.Export(webkit, "webkit_user_content_manager_add_script"))(
                manager, script);
            ((delegate* unmanaged<nint, void>)WebKitGtk.Export(webkit, "webkit_user_script_unref"))(script);
        }
    }

    private ulong Connect(nint instance, string signal, nint handler)
    {
        var connect = (delegate* unmanaged<nint, byte*, nint, nint, nint, int, ulong>)
            WebKitGtk.Export(WebKitGtk.GObject, "g_signal_connect_data");
        fixed (byte* name = Utf8(signal))
        {
            return connect(instance, name, handler, _self, 0, 0);
        }
    }

    [UnmanagedCallersOnly]
    private static int NoContextMenu(nint view, nint menu) => 1; // handled: the engine shows none

    // ---- What the page does, on the toolkit's thread -------------------------

    // A navigation or a new window: the first waits for the app, the second is never opened by the view.
    [UnmanagedCallersOnly]
    private static int DecidePolicy(nint view, nint decision, int type, nint self)
    {
        const int Navigation = 0, NewWindow = 1;
        if (Of(self) is not { } page)
        {
            return 0;
        }

        if (type is not (Navigation or NewWindow))
        {
            return DownloadUnshown(decision); // a response
        }

        nint webkit = WebKitGtk.WebKit;
        nint action = ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(
            webkit, "webkit_navigation_policy_decision_get_navigation_action"))(decision);
        nint request = ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(
            webkit, "webkit_navigation_action_get_request"))(action);
        string address = Text(webkit, "webkit_uri_request_get_uri", request);
        bool byUser = ((delegate* unmanaged<nint, int>)WebKitGtk.Export(
            webkit, "webkit_navigation_action_is_user_gesture"))(action) != 0;
        if (type == NewWindow)
        {
            Answer(decision, use: false);
            page.OnApp(view => view.NewWindow(address, byUser));
            return 1;
        }

        int navigation = ((delegate* unmanaged<nint, int>)WebKitGtk.Export(
            webkit, "webkit_navigation_action_get_navigation_type"))(action);
        WebNavigationKind kind = navigation switch
        {
            2 => WebNavigationKind.BackOrForward,
            3 => WebNavigationKind.Reload,
            _ => WebNavigationKind.New,
        };
        ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(WebKitGtk.GObject, "g_object_ref"))(decision);
        page.Decide(decision, view => view.MayOpen(address, byUser, kind));
        return 1;
    }

    // A script's window.open, which comes here rather than as a new window's decision: no view is made for it.
    [UnmanagedCallersOnly]
    private static nint Create(nint view, nint action, nint self)
    {
        if (Of(self) is { } page)
        {
            nint webkit = WebKitGtk.WebKit;
            nint request = ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(
                webkit, "webkit_navigation_action_get_request"))(action);
            string address = Text(webkit, "webkit_uri_request_get_uri", request);
            bool byUser = ((delegate* unmanaged<nint, int>)WebKitGtk.Export(
                webkit, "webkit_navigation_action_is_user_gesture"))(action) != 0;
            page.OnApp(view => view.NewWindow(address, byUser));
        }

        return 0;
    }

    // The app's answer to a decision held for it, back on the toolkit's thread; the hold let go.
    private static void Answer(nint decision, bool use)
    {
        string function = use ? "webkit_policy_decision_use" : "webkit_policy_decision_ignore";
        ((delegate* unmanaged<nint, void>)WebKitGtk.Export(WebKitGtk.WebKit, function))(decision);
    }

    // Asks the app on its thread, and answers the held decision on the toolkit's, a view gone or not.
    private void Decide(nint decision, Func<LinuxWebView, bool> ask)
    {
        void Reply(bool use) => WebKitGtk.Invoke(() =>
        {
            Answer(decision, use);
            ((delegate* unmanaged<nint, void>)WebKitGtk.Export(WebKitGtk.GObject, "g_object_unref"))(decision);
        });

        if (_app == null)
        {
            Reply(ask(this));
            return;
        }

        Action run = () =>
        {
            bool use = !_disposed && ask(this);
            Reply(use);
            if (!_disposed)
            {
                Tell(NativeViewNews.Changed);
            }
        };
        _app.Post(static state => ((Action)state!)(), run);
    }

    [UnmanagedCallersOnly]
    private static void MessageFromPage(nint manager, nint value, nint self)
    {
        if (Of(self) is not { } page)
        {
            return;
        }

        if (WebKitGtk.GtkVersion != 4)
        {
            value = ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(
                WebKitGtk.WebKit, "webkit_javascript_result_get_js_value"))(value); // 4.x hands a result holding it
        }

        nint utf8 = ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(WebKitGtk.WebKit, "jsc_value_to_string"))(value);
        string text = Marshal.PtrToStringUTF8(utf8) ?? "";
        ((delegate* unmanaged<nint, void>)WebKitGtk.Export(WebKitGtk.GObject, "g_free"))(utf8);
        page.OnApp(view => view._events.MessageReceived(text));
    }

    // ---- The app's answers, on its thread ------------------------------------

    // Whether a page may open in the view: one the settings allow and the app lets through. One of the app's own
    // schemes is told to the app and opened nowhere; a mail link the person clicked goes to the mail app.
    private bool MayOpen(string address, bool byUser, WebNavigationKind kind)
    {
        bool allowed = _settings.Allows(address);
        bool asked = allowed || _settings.IsOwnScheme(address);
        if (asked && _events.NavigationStarting(address, byUser, kind) && allowed)
        {
            return true;
        }

        if (!asked && byUser && address.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            LinuxUrls.Open(address);
        }

        return false;
    }

    // A new window is never opened: the app takes it, or a web or mail address the person clicked goes to the
    // system's browser.
    private void NewWindow(string address, bool byUser)
    {
        if (!_events.NewWindowRequested(address) && byUser && Links.CanOpen(address))
        {
            LinuxUrls.Open(address);
        }
    }

    // ---- What the app asks ---------------------------------------------------

    public void PostMessage(ReadOnlySpan<char> text) =>
        RunScriptNow("window.__gpucs && window.__gpucs(" + ScriptString(text) + ");");

    public void RunScript(string script) => RunScriptNow(script);

    private void RunScriptNow(string script) => OnView(view =>
    {
        nint webkit = WebKitGtk.WebKit;
        fixed (byte* text = Utf8(script))
        {
            if (NativeLibrary.TryGetExport(webkit, "webkit_web_view_evaluate_javascript", out nint evaluate))
            {
                ((delegate* unmanaged<nint, byte*, nint, nint, nint, nint, nint, nint, void>)evaluate)(
                    view, text, -1, 0, 0, 0, 0, 0);
            }
            else
            {
                ((delegate* unmanaged<nint, byte*, nint, nint, nint, void>)WebKitGtk.Export(
                    webkit, "webkit_web_view_run_javascript"))(view, text, 0, 0, 0); // before 2.40
            }
        }
    });

    // Text as a script's string literal: quotes, backslashes, controls, line and paragraph separators and each half
    // of a surrogate pair escaped, so nothing in it ends the string or the script.
    internal static string ScriptString(ReadOnlySpan<char> text)
    {
        var literal = new StringBuilder(text.Length + 2);
        literal.Append('"');
        foreach (char character in text)
        {
            if (character is '"' or '\\')
            {
                literal.Append('\\').Append(character);
            }
            else if (character < ' ' || character is '\u2028' or '\u2029' || char.IsSurrogate(character))
            {
                literal.Append("\\u").Append(((int)character).ToString("x4", null));
            }
            else
            {
                literal.Append(character);
            }
        }

        return literal.Append('"').ToString();
    }
}
