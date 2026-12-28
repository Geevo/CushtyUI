using System.Text;

namespace CushtyUI.Platform;

/// <summary>
/// What a page in WebKit needs whichever system's it is: Linux's WebKitGTK and macOS's WKWebView take the same message
/// bridge and scripts, and their downloads are named the same way.
/// </summary>
internal static class WebKitPage
{
    // The page's side of the message bridge: cushtyui.postMessage(text) and cushtyui's message events, over WebKit's
    // script message handler named cushtyui. What the app sends is delivered by __cushtyui, which the page can't
    // replace.
    public const string Bridge = """
        (() => {
          const handlers = window.webkit && window.webkit.messageHandlers;
          const host = handlers && handlers.cushtyui;
          if (!host || window.cushtyui) return;
          const target = new EventTarget();
          const cushtyui = {
            postMessage: text => host.postMessage(String(text)),
            addEventListener: (type, listener) => target.addEventListener(type, listener),
            removeEventListener: (type, listener) => target.removeEventListener(type, listener),
            onmessage: null,
          };
          const deliver = data => {
            const message = new MessageEvent('message', { data });
            target.dispatchEvent(message);
            if (typeof cushtyui.onmessage === 'function') cushtyui.onmessage(message);
          };
          Object.defineProperty(window, 'cushtyui', { value: Object.freeze(cushtyui) });
          Object.defineProperty(window, '__cushtyui', { value: deliver });
        })();
        """;

    // Where a file named as the site suggests goes in a folder: its name, or "name (2).ext" past one there.
    public static string FreePath(string folder, string suggested)
    {
        string name = Path.GetFileName(suggested.Replace('\\', '/'));
        if (name.Length == 0 || name is "." or "..")
        {
            name = "download";
        }

        string path = Path.Combine(folder, name);
        string stem = Path.GetFileNameWithoutExtension(name), extension = Path.GetExtension(name);
        for (int copy = 2; File.Exists(path) || Directory.Exists(path); copy++)
        {
            path = Path.Combine(folder, $"{stem} ({copy}){extension}");
        }

        return path;
    }

    // Text as a script's string literal: quotes, backslashes, controls, line and paragraph separators and each half
    // of a surrogate pair escaped, so nothing in it ends the string or the script.
    public static string ScriptString(ReadOnlySpan<char> text)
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
