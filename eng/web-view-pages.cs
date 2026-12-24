// Pages for the web view's run on the Mac (.github/workflows/mac.yml), served on 127.0.0.1 only: a page with words to
// find and an icon, one that downloads a file as it opens, and one behind a sign-in. Each request is logged to the file
// given. Until it is stopped:
//   dotnet run eng/web-view-pages.cs <port> <log>
using System.Net;
using System.Text;

const string Index = """
    <!doctype html><html><head><meta charset="utf-8"><title>Local test page</title>
    <link rel="icon" href="/icon.png">
    <style>body { font: 16px system-ui; margin: 24px; } p { max-width: 40em; }
    #pad { position: fixed; top: 8px; right: 8px; padding: 8px 12px; border: 2px solid #888; background: #eee; }
    #pad:hover { background: #fc0; border-color: #c60; }</style></head><body>
    <h2>A page served from 127.0.0.1</h2>
    <p>A needle in the first line, a second needle here, and the third needle at the end.</p>
    <p><a href="/file.csv">A file to download</a> &middot; <a href="/auth">A page behind a sign-in</a></p>
    <p><input id="field" placeholder="A field to type in"></p>
    <p id="where"></p>
    <div id="pad">Pointer: <span id="moves">0</span> moves, <span id="clicks">0</span> clicks,
    <span id="wheels">0</span> wheels</div>
    <script>
      document.getElementById('where').textContent = 'Opened at ' + location.href;
      const pad = document.getElementById('pad');
      for (const [kind, id] of [['mousemove', 'moves'], ['click', 'clicks'], ['wheel', 'wheels']]) {
        const count = document.getElementById(id);
        pad.addEventListener(kind, () => { count.textContent = +count.textContent + 1; });
      }
      if (location.search === '?download') setTimeout(() => { location.href = '/file.csv'; }, 300);
    </script>
    </body></html>
    """;

// 16 by 16 pixels of one red.
byte[] icon = Convert.FromBase64String(
    "iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAIAAACQkWg2AAAAFklEQVR4nGO4o2FDEmIY1TCqYfhqAAC/xkAQosL08QAAAABJRU5ErkJggg==");
string file = "name,count\n" + string.Concat(Enumerable.Range(0, 2000).Select(row => $"row {row},{row}\n"));

using var log = new StreamWriter(args[1], append: true) { AutoFlush = true };
using var listener = new HttpListener();
listener.Prefixes.Add($"http://127.0.0.1:{args[0]}/");
listener.Start();
while (true)
{
    HttpListenerContext context = listener.GetContext();
    // Read first: the request is gone once it is answered.
    string request = $"{context.Request.HttpMethod} {context.Request.RawUrl}";
    try
    {
        int status = Answer(context.Request, context.Response);
        log.WriteLine($"{request} {status}");
    }
    catch (HttpListenerException error)
    {
        // The browser gave up on the request, as it does with a page left before it has loaded.
        log.WriteLine($"{request} {error.Message}");
    }
}

// Answers a request and gives the status it was answered with.
int Answer(HttpListenerRequest request, HttpListenerResponse response)
{
    switch (request.Url!.AbsolutePath)
    {
        case "/" or "/index.html":
            return Send(response, 200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(Index));
        case "/icon.png" or "/favicon.ico":
            return Send(response, 200, "image/png", icon);
        case "/file.csv":
            response.AddHeader("Content-Disposition", "attachment; filename=\"file.csv\"");
            return Send(response, 200, "text/csv", Encoding.UTF8.GetBytes(file));
        case "/auth" when request.Headers["Authorization"] == null:
            response.AddHeader("WWW-Authenticate", "Basic realm=\"CushtyUI test\"");
            return Send(response, 401, "text/html", "<title>Sign in needed</title><h2>401: sign in needed</h2>"u8);
        case "/auth":
            return Send(response, 200, "text/html", "<title>Signed in</title><h2>Signed in</h2>"u8);
        default:
            return Send(response, 404, "text/plain", "not found"u8);
    }
}

static int Send(HttpListenerResponse response, int status, string type, ReadOnlySpan<byte> body)
{
    response.StatusCode = status;
    response.ContentType = type;
    response.ContentLength64 = body.Length;
    response.OutputStream.Write(body);
    response.Close();
    return status;
}
