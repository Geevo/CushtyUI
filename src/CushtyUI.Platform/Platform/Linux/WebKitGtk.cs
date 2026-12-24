using System.Globalization;
using System.Runtime.InteropServices;

namespace CushtyUI.Platform.Linux;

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
    private static delegate* unmanaged<int, delegate* unmanaged<nint, int>, nint, nint, uint> s_idle;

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

        var thread = new Thread(() => Run(compositor.ClientFd, compositor.SocketName))
        {
            IsBackground = true,
            Name = "CushtyUI WebKitGTK",
        };
        thread.Start();
    }

    private static void Run(int fd, string? socket)
    {
        string? failure;
        try
        {
            failure = Load()
                ?? (Init(fd, socket) ? null : $"GTK {GtkVersion} couldn't connect to the app's compositor");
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
                s_idle = (delegate* unmanaged<int, delegate* unmanaged<nint, int>, nint, nint, uint>)
                    Export(s_glib, "g_idle_add_full");
                return null;
            }
        }

        return "WebKitGTK isn't installed: webkitgtk6.0 or webkit2gtk4.1 on Fedora, libwebkitgtk-6.0-4 or "
            + "libwebkit2gtk-4.1-0 on Debian and Ubuntu, webkitgtk-6.0 or webkit2gtk-4.1 on Arch";
    }

    // GTK on Wayland only, connected by the descriptor in WAYLAND_SOCKET, which libwayland takes and clears. The
    // engine's web processes start GTK on the display its own is on, by name: the compositor's socket, in the process's
    // native environment only, which the engine spawns from (the app's own child processes are started from .NET's
    // copy, and never meet it). Without it they found the desktop's compositor, or on X11 none, and stopped.
    private static bool Init(int fd, string? socket)
    {
        if (socket != null)
        {
            setenv("WAYLAND_DISPLAY", socket, 1);
        }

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
        if (ok)
        {
            UseCompositorInputMethod();
        }

        if (backend != null)
        {
            setenv("GDK_BACKEND", backend, 1);
        }

        return ok;
    }

    /// <summary>Gives <paramref name="view"/> its window's keyboard focus; on the toolkit's thread.</summary>
    public static void Focus(nint view) =>
        ((delegate* unmanaged<nint, void>)Export(s_gtk, "gtk_widget_grab_focus"))(view);

    // The names of the pointers the engine asks for (CSS's), as the app's: GTK 3 hands out one cursor a name, so its
    // own for each name is compared; GTK 4 says the name.
    private static readonly (string Name, PointerCursor Cursor)[] Cursors =
    [
        ("default", PointerCursor.Default), ("pointer", PointerCursor.Pointer), ("text", PointerCursor.Text),
        ("vertical-text", PointerCursor.Text), ("crosshair", PointerCursor.Crosshair), ("move", PointerCursor.Move),
        ("all-scroll", PointerCursor.Move), ("grab", PointerCursor.Grab), ("grabbing", PointerCursor.Grabbing),
        ("not-allowed", PointerCursor.NotAllowed), ("no-drop", PointerCursor.NotAllowed),
        ("wait", PointerCursor.Wait), ("progress", PointerCursor.Progress),
        ("ew-resize", PointerCursor.ResizeHorizontal), ("col-resize", PointerCursor.ResizeHorizontal),
        ("e-resize", PointerCursor.ResizeHorizontal), ("w-resize", PointerCursor.ResizeHorizontal),
        ("ns-resize", PointerCursor.ResizeVertical), ("row-resize", PointerCursor.ResizeVertical),
        ("n-resize", PointerCursor.ResizeVertical), ("s-resize", PointerCursor.ResizeVertical),
        ("nwse-resize", PointerCursor.ResizeDiagonalDown), ("nw-resize", PointerCursor.ResizeDiagonalDown),
        ("se-resize", PointerCursor.ResizeDiagonalDown), ("nesw-resize", PointerCursor.ResizeDiagonalUp),
        ("ne-resize", PointerCursor.ResizeDiagonalUp), ("sw-resize", PointerCursor.ResizeDiagonalUp),
    ];

    private static nint[]? s_cursors; // GTK 3's cursor for each name, made once

    /// <summary>The pointer <paramref name="view"/> shows now; on the toolkit's thread.</summary>
    public static PointerCursor CursorOf(nint view)
    {
        if (GtkVersion == 4)
        {
            nint cursor = ((delegate* unmanaged<nint, nint>)Export(s_gtk, "gtk_widget_get_cursor"))(view);
            string? name = cursor == 0 ? null
                : Marshal.PtrToStringUTF8(((delegate* unmanaged<nint, nint>)Export(s_gtk, "gdk_cursor_get_name"))(
                    cursor));
            foreach ((string known, PointerCursor shape) in Cursors)
            {
                if (known == name)
                {
                    return shape;
                }
            }

            return PointerCursor.Default;
        }

        nint window = ((delegate* unmanaged<nint, nint>)Export(s_gtk, "gtk_widget_get_window"))(view);
        nint shown = window == 0 ? 0
            : ((delegate* unmanaged<nint, nint>)Export(s_gtk, "gdk_window_get_cursor"))(window);
        if (shown == 0)
        {
            return PointerCursor.Default;
        }

        if (s_cursors == null)
        {
            nint display = ((delegate* unmanaged<nint, nint>)Export(s_gtk, "gtk_widget_get_display"))(view);
            var make = (delegate* unmanaged<nint, byte*, nint>)Export(s_gtk, "gdk_cursor_new_from_name");
            s_cursors = new nint[Cursors.Length];
            for (int i = 0; i < Cursors.Length; i++)
            {
                fixed (byte* name = System.Text.Encoding.UTF8.GetBytes(Cursors[i].Name + "\0"))
                {
                    s_cursors[i] = make(display, name);
                }
            }
        }

        int found = Array.IndexOf(s_cursors, shown);
        return found >= 0 ? Cursors[found].Cursor : PointerCursor.Default;
    }

    // The toolkit's input method: the compositor's (text input), which hands it what the app's window composes, unless
    // GTK_IM_MODULE names another.
    private static void UseCompositorInputMethod()
    {
        nint settings = ((delegate* unmanaged<nint>)Export(s_gtk, "gtk_settings_get_default"))();
        if (settings == 0 || GtkVersion == 4)
        {
            return; // GTK 4 takes the compositor's on Wayland by itself
        }

        fixed (byte* property = "gtk-im-module\0"u8, value = "wayland\0"u8)
        {
            ((delegate* unmanaged<nint, byte*, byte*, nint, void>)Export(s_gobject, "g_object_set"))(
                settings, property, value, 0);
        }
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
                    // Queued on the toolkit's loop, waking it: g_main_context_invoke ran the work on the calling
                    // thread when the loop was between iterations, and WebKit, called from the app's, aborted.
                    s_idle(0 /* G_PRIORITY_DEFAULT */, &RunQueuedThere, 0, 0);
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
                Console.Error.WriteLine($"CushtyUI WebKitGTK: {error}");
            }
        }
    }
}
