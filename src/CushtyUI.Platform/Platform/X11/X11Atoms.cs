using System.Text;
using CushtyUI.Platform.Linux;

namespace CushtyUI.Platform.X11;

/// <summary>
/// The atoms the X11 backend names properties, messages and selections by: X11's own few with fixed numbers, the rest
/// asked of the server once as the connection opens, all the requests sent before the first reply is read.
/// </summary>
internal static unsafe class X11Atoms
{
    // Fixed by the core protocol.
    public const uint Primary = 1, Atom = 4, Cardinal = 6, ResourceManager = 23, String = 31, Window = 33;
    public const uint WmName = 39, WmNormalHints = 40, WmSizeHints = 41, WmClass = 67, WmTransientFor = 68;
    public const uint WmClientMachine = 36;

    public static uint WmProtocols, WmDeleteWindow, WmChangeState, NetWmPing, NetWmName, NetWmPid, Utf8String;
    public static uint NetWmState, NetWmStateMaximizedVert, NetWmStateMaximizedHorz, NetWmStateFullscreen;
    public static uint NetWmStateHidden, NetWmStateModal, NetWmWindowType, NetWmWindowTypeNormal;
    public static uint NetWmWindowTypeDialog, MotifWmHints, NetWmMoveResize, GtkShowWindowMenu, GtkFrameExtents;
    public static uint NetWmIcon, NetActiveWindow, NetSupported, NetWmUserTime, NetFrameExtents;
    public static uint Clipboard, Targets, Incr, TextPlainUtf8, TextPlain, TextHtml, Selection;
    public static uint NetWmStateAbove, NetWmStateDemandsAttention, NetWorkarea, WmHints;

    /// <summary>Asks the server for every atom, the requests together, then reads the replies.</summary>
    public static void Intern(nint connection)
    {
        string[] names =
        [
            "WM_PROTOCOLS", "WM_DELETE_WINDOW", "WM_CHANGE_STATE", "_NET_WM_PING", "_NET_WM_NAME", "_NET_WM_PID",
            "UTF8_STRING", "_NET_WM_STATE", "_NET_WM_STATE_MAXIMIZED_VERT", "_NET_WM_STATE_MAXIMIZED_HORZ",
            "_NET_WM_STATE_FULLSCREEN", "_NET_WM_STATE_HIDDEN", "_NET_WM_STATE_MODAL", "_NET_WM_WINDOW_TYPE",
            "_NET_WM_WINDOW_TYPE_NORMAL", "_NET_WM_WINDOW_TYPE_DIALOG", "_MOTIF_WM_HINTS", "_NET_WM_MOVERESIZE",
            "_GTK_SHOW_WINDOW_MENU", "_GTK_FRAME_EXTENTS", "_NET_WM_ICON", "_NET_ACTIVE_WINDOW", "_NET_SUPPORTED",
            "_NET_WM_USER_TIME", "_NET_FRAME_EXTENTS", "CLIPBOARD", "TARGETS", "INCR", "text/plain;charset=utf-8",
            "text/plain", "text/html", "CUSHTY_SELECTION", "_NET_WM_STATE_ABOVE", "_NET_WM_STATE_DEMANDS_ATTENTION",
            "_NET_WORKAREA", "WM_HINTS",
        ];
        uint[] atoms = InternAll(connection, names);
        int next = 0;
        WmProtocols = atoms[next++];
        WmDeleteWindow = atoms[next++];
        WmChangeState = atoms[next++];
        NetWmPing = atoms[next++];
        NetWmName = atoms[next++];
        NetWmPid = atoms[next++];
        Utf8String = atoms[next++];
        NetWmState = atoms[next++];
        NetWmStateMaximizedVert = atoms[next++];
        NetWmStateMaximizedHorz = atoms[next++];
        NetWmStateFullscreen = atoms[next++];
        NetWmStateHidden = atoms[next++];
        NetWmStateModal = atoms[next++];
        NetWmWindowType = atoms[next++];
        NetWmWindowTypeNormal = atoms[next++];
        NetWmWindowTypeDialog = atoms[next++];
        MotifWmHints = atoms[next++];
        NetWmMoveResize = atoms[next++];
        GtkShowWindowMenu = atoms[next++];
        GtkFrameExtents = atoms[next++];
        NetWmIcon = atoms[next++];
        NetActiveWindow = atoms[next++];
        NetSupported = atoms[next++];
        NetWmUserTime = atoms[next++];
        NetFrameExtents = atoms[next++];
        Clipboard = atoms[next++];
        Targets = atoms[next++];
        Incr = atoms[next++];
        TextPlainUtf8 = atoms[next++];
        TextPlain = atoms[next++];
        TextHtml = atoms[next++];
        Selection = atoms[next++];
        NetWmStateAbove = atoms[next++];
        NetWmStateDemandsAttention = atoms[next++];
        NetWorkarea = atoms[next++];
        WmHints = atoms[next];
    }

    /// <summary>The atoms of these names, made where the server has none yet.</summary>
    public static uint[] InternAll(nint connection, string[] names)
    {
        var cookies = new uint[names.Length];
        for (int i = 0; i < names.Length; i++)
        {
            byte[] name = Encoding.ASCII.GetBytes(names[i]);
            fixed (byte* text = name)
            {
                cookies[i] = Xcb.xcb_intern_atom(connection, 0, (ushort)name.Length, text);
            }
        }

        var atoms = new uint[names.Length];
        for (int i = 0; i < names.Length; i++)
        {
            byte* reply = Xcb.xcb_intern_atom_reply(connection, cookies[i], null);
            if (reply != null)
            {
                const int AtomField = 8;
                atoms[i] = Xcb.U32(reply, AtomField);
                Libc.free(reply);
            }
        }

        return atoms;
    }
}
