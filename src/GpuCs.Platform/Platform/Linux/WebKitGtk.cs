using System.Globalization;
using System.Runtime.InteropServices;

namespace GpuCs.Platform.Linux;

/// <summary>
/// WebKitGTK, loaded by name as the first page asks, never linked: 6.0 (GTK 4) first, then 4.1 and 4.0 (GTK 3). Its
/// toolkit runs on a thread of its own, every call to it made there, and draws into the app's own compositor
/// (<see cref="WebCompositor"/>), handed its end of a socket pair as it starts, so it never reaches the desktop's.
/// The engine is loaded and started on that thread too: the app's thread never waits for it.
/// </summary>
internal static unsafe partial class WebKitGtk
{
    private static readonly (string WebKit, string Gtk, int Version)[] Engines =
    [
        ("libwebkitgtk-6.0.so.4", "libgtk-4.so.1", 4),
        ("libwebkit2gtk-4.1.so.0", "libgtk-3.so.0", 3),
        ("libwebkit2gtk-4.0.so.37", "libgtk-3.so.0", 3),
    ];

    private enum State
    {
        None,
        Starting,
        Running,
        Failed,
    }

    private static readonly Lock QueueLock = new();
    private static readonly Queue<Action> Queued = new();
    private static State s_state;
    private static nint s_webkit, s_gtk, s_glib, s_gobject;
    private static delegate* unmanaged<nint, delegate* unmanaged<nint, int>, nint, void> s_invoke;

    /// <summary>Why there are no web pages here, once the engine failed to load or start; null till then.</summary>
    public static string? Failure { get; private set; }

    /// <summary>The engine's file, once loaded.</summary>
    public static string? Engine { get; private set; }

    /// <summary>GTK's major version: 4 with WebKitGTK 6.0, 3 with 4.1 and 4.0.</summary>
    public static int GtkVersion { get; private set; }

    public static nint WebKit => s_webkit;

    public static nint Gtk => s_gtk;

    public static nint GObject => s_gobject;

    /// <summary>
    /// Starts loading the engine and its toolkit on their thread, connected to <paramref name="compositor"/>. What's
    /// asked of it meanwhile (<see cref="Invoke"/>) runs once it has started, or once it failed, with
    /// <see cref="Failure"/> saying why.
    /// </summary>
    public static void Start(WebCompositor compositor)
    {
        lock (QueueLock)
        {
            if (s_state != State.None)
            {
                return;
            }

            s_state = State.Starting;
        }

        var thread = new Thread(() => Run(compositor.ClientFd)) { IsBackground = true, Name = "gpu-cs WebKitGTK" };
        thread.Start();
    }

    private static void Run(int fd)
    {
        string? failure;
        try
        {
            failure = Load() ?? (Init(fd) ? null : $"GTK {GtkVersion} couldn't connect to the app's compositor");
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            failure = $"{Engine} couldn't start: {error.Message}";
        }

        lock (QueueLock)
        {
            Failure = failure;
            s_state = failure == null ? State.Running : State.Failed;
        }

        RunQueued(0);
        if (failure != null)
        {
            return;
        }

        var iterate = (delegate* unmanaged<nint, int, int>)Export(s_glib, "g_main_context_iteration");
        while (true)
        {
            iterate(0, 1);
        }
    }

    // The first engine there is, with its toolkit and GLib; why not, where there's none.
    private static string? Load()
    {
        foreach ((string webkit, string gtk, int version) in Engines)
        {
            if (NativeLibrary.TryLoad(webkit, out s_webkit))
            {
                Engine = webkit;
                GtkVersion = version;
                s_gtk = NativeLibrary.Load(gtk);
                s_glib = NativeLibrary.Load("libglib-2.0.so.0");
                s_gobject = NativeLibrary.Load("libgobject-2.0.so.0");
                s_invoke = (delegate* unmanaged<nint, delegate* unmanaged<nint, int>, nint, void>)
                    Export(s_glib, "g_main_context_invoke");
                return null;
            }
        }

        return "WebKitGTK isn't installed: webkitgtk6.0 or webkit2gtk4.1 on Fedora, libwebkitgtk-6.0-4 or "
            + "libwebkit2gtk-4.1-0 on Debian and Ubuntu, webkitgtk-6.0 or webkit2gtk-4.1 on Arch";
    }

    // GTK on Wayland only, connected by the descriptor in WAYLAND_SOCKET, which libwayland takes and clears.
    private static bool Init(int fd)
    {
        fixed (byte* wayland = "wayland\0"u8)
        {
            ((delegate* unmanaged<byte*, void>)Export(s_gtk, "gdk_set_allowed_backends"))(wayland);
        }

        string? backend = Environment.GetEnvironmentVariable("GDK_BACKEND");
        if (backend != null)
        {
            unsetenv("GDK_BACKEND");
        }

        setenv("WAYLAND_SOCKET", fd.ToString(CultureInfo.InvariantCulture), 1);
        bool ok = GtkVersion == 4
            ? ((delegate* unmanaged<int>)Export(s_gtk, "gtk_init_check"))() != 0
            : ((delegate* unmanaged<int*, byte***, int>)Export(s_gtk, "gtk_init_check"))(null, null) != 0;
        unsetenv("WAYLAND_SOCKET");
        if (backend != null)
        {
            setenv("GDK_BACKEND", backend, 1);
        }

        return ok;
    }

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int setenv(string name, string value, int overwrite);

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int unsetenv(string name);

    /// <summary>A function of the engine, its toolkit or GLib.</summary>
    public static nint Export(nint library, string name) => NativeLibrary.GetExport(library, name);

    /// <summary>
    /// Runs <paramref name="work"/> on the toolkit's thread soon: once it has started, or on this thread at once if
    /// it failed to (the work sees <see cref="Failure"/>).
    /// </summary>
    public static void Invoke(Action work)
    {
        lock (QueueLock)
        {
            if (s_state != State.Failed)
            {
                Queued.Enqueue(work);
                if (s_state == State.Running)
                {
                    s_invoke(0, &RunQueuedThere, 0);
                }

                return;
            }
        }

        work();
    }

    [UnmanagedCallersOnly]
    private static int RunQueuedThere(nint data) => RunQueued(data);

    private static int RunQueued(nint data)
    {
        while (true)
        {
            Action? work;
            lock (QueueLock)
            {
                if (!Queued.TryDequeue(out work))
                {
                    return 0;
                }
            }

            try
            {
                work();
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"gpu-cs WebKitGTK: {error}");
            }
        }
    }
}
