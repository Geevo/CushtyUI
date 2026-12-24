using System.Runtime.InteropServices;
using System.Text;

namespace CushtyUI.Platform.Sdl3;

/// <summary>
/// A drag out of the window to another app on Wayland (<see cref="IWindowControls.BeginDragOut"/>).
/// <para>SDL has no drag source, so this is one: a <c>wl_data_source</c> offering the files as <c>text/uri-list</c>
/// and as text, and <c>wl_data_device.start_drag</c> with the serial of the press our own pointer heard
/// (<see cref="WindowMove"/>). The compositor then has the pointer until the release: it sends the window a leave,
/// which SDL turns into a release of the button, and a target asks for the data with <c>send</c>.</para>
/// <para>The source and its device are on a queue of their own, which SDL's event loop never dispatches, so a
/// thread reads the display for them while the drag lasts (libwayland's way for a second reader), writes what a
/// target asks for and, at <c>dnd_finished</c> or <c>cancelled</c>, lets them go and says how it ended.</para>
/// </summary>
internal static unsafe class WaylandDragOut
{
    private const string Wl = "libwayland-client.so.0";
    private const string LibC = "libc";
    private const uint DestroyFlag = 1; // WL_MARSHAL_FLAG_DESTROY
    private const uint ActionCopy = 1, ActionMove = 2; // wl_data_device_manager.dnd_action

    [StructLayout(LayoutKind.Explicit, Size = 8)]
    private struct WaylandArgument
    {
        [FieldOffset(0)] public uint Unsigned;
        [FieldOffset(0)] public nint Pointer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }

    [DllImport(Wl)]
    private static extern nint wl_display_create_queue(nint display);

    [DllImport(Wl)]
    private static extern nint wl_proxy_create_wrapper(nint proxy);

    [DllImport(Wl)]
    private static extern void wl_proxy_wrapper_destroy(nint wrapper);

    [DllImport(Wl)]
    private static extern void wl_proxy_set_queue(nint proxy, nint queue);

    [DllImport(Wl)]
    private static extern nint wl_proxy_marshal_array_flags(
        nint proxy, uint opcode, void* iface, uint version, uint flags, WaylandArgument* args);

    [DllImport(Wl)]
    private static extern int wl_proxy_add_listener(nint proxy, void** implementation, nint data);

    [DllImport(Wl)]
    private static extern int wl_display_prepare_read_queue(nint display, nint queue);

    [DllImport(Wl)]
    private static extern int wl_display_read_events(nint display);

    [DllImport(Wl)]
    private static extern void wl_display_cancel_read(nint display);

    [DllImport(Wl)]
    private static extern int wl_display_dispatch_queue_pending(nint display, nint queue);

    [DllImport(Wl)]
    private static extern int wl_display_flush(nint display);

    [DllImport(Wl)]
    private static extern int wl_display_get_fd(nint display);

    [DllImport(LibC, SetLastError = true)]
    private static extern int poll(PollFd* fds, nuint count, int timeout);

    [DllImport(LibC, SetLastError = true)]
    private static extern nint write(int fd, byte* buffer, nuint count);

    [DllImport(LibC)]
    private static extern int close(int fd);

    private static void* s_sourceIface, s_deviceIface;
    private static void** s_sourceListener, s_deviceListener;
    private static nint s_queue;

    // The drag going on: one at a time. Set on the main thread before the worker starts, then the worker's.
    private static volatile bool s_active;
    private static nint s_display, s_wrapper, s_source, s_device;
    private static byte[] s_uriList = [], s_text = [];
    private static uint s_action;
    private static DragOutResult? s_result;
    private static readonly List<nint> Offers = [];

    /// <summary>The compositor offers a data device manager and a seat to drag with.</summary>
    public static bool Available =>
        WindowMove.Display != 0 && WindowMove.DataDeviceManager != 0 && WindowMove.Seat != 0;

    /// <summary>
    /// Starts the drag from <paramref name="surface"/>, the window's. False where it can't: no data device manager at
    /// version 3, the button already up, or a drag going on.
    /// </summary>
    public static bool Begin(nint surface, DragOutData data, Action<DragOutResult> ended)
    {
        WindowMove.Drain(); // the press's serial, and whether the button is still down
        nint display = WindowMove.Display;
        nint manager = WindowMove.DataDeviceManager;
        if (s_active || display == 0 || manager == 0 || surface == 0 || WindowMove.Seat == 0
            || !WindowMove.LeftHeld || WindowMove.PressSerial == 0 || !Prepare(display))
        {
            return false;
        }

        s_display = display;
        s_uriList = data.Files.Count > 0 ? Encoding.UTF8.GetBytes(data.UriList()) : [];
        s_text = Encoding.UTF8.GetBytes(data.PlainText());
        s_action = 0;
        s_result = null;
        Offers.Clear();

        s_wrapper = wl_proxy_create_wrapper(manager);
        wl_proxy_set_queue(s_wrapper, s_queue); // what the manager makes is on our queue
        WaylandArgument* args = stackalloc WaylandArgument[4];
        args[0].Pointer = 0; // wl_data_device_manager.create_data_source(new_id)
        s_source = wl_proxy_marshal_array_flags(s_wrapper, 0, s_sourceIface, 3, 0, args);
        wl_proxy_add_listener(s_source, s_sourceListener, 0);
        if (s_uriList.Length > 0)
        {
            Offer("text/uri-list\0"u8);
        }

        Offer("text/plain;charset=utf-8\0"u8);
        Offer("text/plain\0"u8);
        Offer("UTF8_STRING\0"u8); // what X11 apps under Xwayland ask for
        uint actions = 0;
        if ((data.Actions & DragOutActions.Copy) != 0)
        {
            actions |= ActionCopy;
        }

        if ((data.Actions & DragOutActions.Move) != 0)
        {
            actions |= ActionMove;
        }

        args[0].Unsigned = actions == 0 ? ActionCopy : actions; // wl_data_source.set_actions(dnd_actions)
        wl_proxy_marshal_array_flags(s_source, 2, null, 3, 0, args);

        args[0].Pointer = 0; // wl_data_device_manager.get_data_device(new_id, seat)
        args[1].Pointer = WindowMove.Seat;
        s_device = wl_proxy_marshal_array_flags(s_wrapper, 1, s_deviceIface, 3, 0, args);
        wl_proxy_add_listener(s_device, s_deviceListener, 0);

        args[0].Pointer = s_source; // wl_data_device.start_drag(source, origin, icon, serial)
        args[1].Pointer = surface;
        args[2].Pointer = 0;
        args[3].Unsigned = WindowMove.PressSerial;
        wl_proxy_marshal_array_flags(s_device, 0, null, 3, 0, args);
        wl_display_flush(display);

        s_active = true;
        var worker = new Thread(() => Serve(ended)) { IsBackground = true, Name = "CushtyUI drag out" };
        worker.Start();
        return true;
    }

    private static void Offer(ReadOnlySpan<byte> mime)
    {
        fixed (byte* text = mime)
        {
            WaylandArgument argument = default; // wl_data_source.offer(mime_type)
            argument.Pointer = (nint)text;
            wl_proxy_marshal_array_flags(s_source, 0, null, 3, 0, &argument);
        }
    }

    private static bool Prepare(nint display)
    {
        if (s_queue != 0)
        {
            return true;
        }

        try
        {
            nint library = NativeLibrary.Load(Wl);
            s_sourceIface = (void*)NativeLibrary.GetExport(library, "wl_data_source_interface");
            s_deviceIface = (void*)NativeLibrary.GetExport(library, "wl_data_device_interface");
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }

        // wl_data_source's events: target, send, cancelled, dnd_drop_performed, dnd_finished, action.
        s_sourceListener = (void**)NativeMemory.Alloc(6, (nuint)sizeof(void*));
        s_sourceListener[0] = (delegate* unmanaged<nint, nint, byte*, void>)&OnTarget;
        s_sourceListener[1] = (delegate* unmanaged<nint, nint, byte*, int, void>)&OnSend;
        s_sourceListener[2] = (delegate* unmanaged<nint, nint, void>)&OnCancelled;
        s_sourceListener[3] = (delegate* unmanaged<nint, nint, void>)&Ignore;
        s_sourceListener[4] = (delegate* unmanaged<nint, nint, void>)&OnFinished;
        s_sourceListener[5] = (delegate* unmanaged<nint, nint, uint, void>)&OnAction;
        // wl_data_device's: data_offer, enter, leave, motion, drop, selection. Our own drag over our own window comes
        // to SDL's device too, which takes the drop; this one only lets go of the offers it is given.
        s_deviceListener = (void**)NativeMemory.Alloc(6, (nuint)sizeof(void*));
        s_deviceListener[0] = (delegate* unmanaged<nint, nint, nint, void>)&OnDataOffer;
        s_deviceListener[1] = (delegate* unmanaged<nint, nint, uint, nint, int, int, nint, void>)&OnEnter;
        s_deviceListener[2] = (delegate* unmanaged<nint, nint, void>)&Ignore;
        s_deviceListener[3] = (delegate* unmanaged<nint, nint, uint, int, int, void>)&OnMotion;
        s_deviceListener[4] = (delegate* unmanaged<nint, nint, void>)&Ignore;
        s_deviceListener[5] = (delegate* unmanaged<nint, nint, nint, void>)&OnSelection;
        s_queue = wl_display_create_queue(display);
        return s_queue != 0;
    }

    // The worker: reads the display for our queue until the drag ends, then lets its objects go and says so.
    private static void Serve(Action<DragOutResult> ended)
    {
        const short PollIn = 1;
        nint display = s_display;
        var fd = new PollFd { Fd = wl_display_get_fd(display), Events = PollIn };
        while (s_result == null)
        {
            while (wl_display_prepare_read_queue(display, s_queue) != 0)
            {
                if (wl_display_dispatch_queue_pending(display, s_queue) < 0)
                {
                    s_result = DragOutResult.Cancelled; // the connection broke
                    break;
                }
            }

            if (s_result != null)
            {
                break;
            }

            wl_display_flush(display);
            fd.Revents = 0;
            if (poll(&fd, 1, 250) > 0)
            {
                wl_display_read_events(display);
            }
            else
            {
                wl_display_cancel_read(display);
            }

            if (wl_display_dispatch_queue_pending(display, s_queue) < 0)
            {
                s_result = DragOutResult.Cancelled;
            }
        }

        // wl_data_source.destroy, wl_data_device.release, wl_data_offer.destroy: each a destructor.
        wl_proxy_marshal_array_flags(s_source, 1, null, 3, DestroyFlag, null);
        wl_proxy_marshal_array_flags(s_device, 2, null, 3, DestroyFlag, null);
        foreach (nint offer in Offers)
        {
            wl_proxy_marshal_array_flags(offer, 2, null, 3, DestroyFlag, null);
        }

        Offers.Clear();
        wl_proxy_wrapper_destroy(s_wrapper);
        wl_display_flush(display);
        DragOutResult result = s_result ?? DragOutResult.Cancelled;
        s_source = s_device = s_wrapper = 0;
        s_active = false;
        ended(result);
    }

    [UnmanagedCallersOnly]
    private static void Ignore(nint data, nint proxy)
    {
    }

    [UnmanagedCallersOnly]
    private static void OnTarget(nint data, nint source, byte* mime)
    {
    }

    [UnmanagedCallersOnly]
    private static void OnSend(nint data, nint source, byte* mime, int fd)
    {
        ReadOnlySpan<byte> asked = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(mime);
        byte[] bytes = asked.SequenceEqual("text/uri-list"u8) ? s_uriList : s_text;
        fixed (byte* start = bytes)
        {
            nuint done = 0;
            while (done < (nuint)bytes.Length)
            {
                nint written = write(fd, start + done, (nuint)bytes.Length - done);
                if (written < 0 && Marshal.GetLastPInvokeError() == 4)
                {
                    continue; // EINTR
                }

                if (written <= 0)
                {
                    break; // the target closed its end
                }

                done += (nuint)written;
            }
        }

        close(fd);
    }

    [UnmanagedCallersOnly]
    private static void OnCancelled(nint data, nint source) => s_result = DragOutResult.Cancelled;

    [UnmanagedCallersOnly]
    private static void OnFinished(nint data, nint source)
        => s_result = s_action == ActionMove ? DragOutResult.Moved : DragOutResult.Copied;

    [UnmanagedCallersOnly]
    private static void OnAction(nint data, nint source, uint action) => s_action = action;

    [UnmanagedCallersOnly]
    private static void OnDataOffer(nint data, nint device, nint offer) => Offers.Add(offer);

    [UnmanagedCallersOnly]
    private static void OnEnter(nint data, nint device, uint serial, nint surface, int x, int y, nint offer)
    {
    }

    [UnmanagedCallersOnly]
    private static void OnMotion(nint data, nint device, uint time, int x, int y)
    {
    }

    [UnmanagedCallersOnly]
    private static void OnSelection(nint data, nint device, nint offer)
    {
    }
}
