using System.Text;
using CushtyUI.Platform.Linux;

namespace CushtyUI.Platform.Wayland;

/// <summary>
/// A drag out of a window to another app, or to another window of this one
/// (<see cref="IWindowControls.BeginDragOut"/>): a <c>wl_data_source</c> that offers the files, and
/// <c>wl_data_device.start_drag</c> with the press's serial. The compositor has the pointer from then till the
/// release, and tells the source what became of it.
/// </summary>
internal static unsafe partial class WaylandConnection
{
    internal const uint CopyAction = 1, MoveAction = 2; // wl_data_device_manager.dnd_action

    private static readonly string[] TextTypes = [PlainText, "text/plain", "UTF8_STRING"];

    // Offered with every drag out, and by no other app: what says that a drop on one of our windows is our own drag.
    internal static readonly string OwnDrag = $"application/x-cushtyui-drag-{Guid.NewGuid():N}";

    private static nint s_dragSource; // the drag going on, one at a time; 0 for none
    private static byte[] s_dragFiles = [], s_dragText = [];
    private static uint s_dragAction; // what the target does with it, as it last said
    private static Action<DragOutResult>? s_dragEnded;

    /// <summary>The compositor can be handed a drag and says how it ended, which it does from version 3.</summary>
    public static bool CanDragOut =>
        DataDevice != 0 && DataDeviceManager != 0 && Wl.wl_proxy_get_version(DataDeviceManager) >= 3;

    /// <summary>
    /// Hands the held press to the compositor as a drag from <paramref name="surface"/>. False where it can't, with
    /// the button already up, or during another drag.
    /// </summary>
    public static bool BeginDragOut(nint surface, DragOutData data, Action<DragOutResult> ended)
    {
        if (!CanDragOut || surface == 0 || !LeftHeld || s_dragSource != 0)
        {
            return false;
        }

        const uint CreateSource = 0, SetActions = 2, StartDrag = 0;
        s_dragFiles = data.Files.Count > 0 ? Encoding.UTF8.GetBytes(data.UriList()) : [];
        s_dragText = Encoding.UTF8.GetBytes(data.PlainText());
        s_dragAction = 0;
        s_dragEnded = ended;
        s_dragSource = Wl.Create(DataDeviceManager, CreateSource, WaylandProtocols.DataSource, [default]);
        Listen(s_dragSource, WaylandObject.DataSource);
        if (s_dragFiles.Length > 0)
        {
            Offer(s_dragSource, UriList.Type);
        }

        foreach (string type in TextTypes)
        {
            Offer(s_dragSource, type);
        }

        Offer(s_dragSource, OwnDrag);
        Wl.Request(s_dragSource, SetActions, [WlArgument.Of(ActionsOf(data.Actions))]);
        nint noIcon = 0;
        Wl.Request(DataDevice, StartDrag,
        [
            WlArgument.Of(s_dragSource), WlArgument.Of(surface), WlArgument.Of(noIcon), WlArgument.Of(PressSerial),
        ]);
        Wl.wl_display_flush(Display);
        LeftHeld = false; // the compositor keeps the release
        return true;
    }

    /// <summary>The protocol's bits for what a target may do.</summary>
    internal static uint ActionsOf(DragOutActions actions)
    {
        uint bits = 0;
        if ((actions & DragOutActions.Copy) != 0)
        {
            bits |= CopyAction;
        }

        if ((actions & DragOutActions.Move) != 0)
        {
            bits |= MoveAction;
        }

        return bits;
    }

    /// <summary>How a drag that a target finished ended, by the action it took last.</summary>
    internal static DragOutResult ResultOf(uint action) =>
        action == MoveAction ? DragOutResult.Moved : DragOutResult.Copied;

    private static void OnDragSource(uint opcode, WlArgument* args)
    {
        switch (opcode)
        {
            case 1: // send(type, fd)
                byte[] asked = Wl.Text((byte*)args[0].Pointer) == UriList.Type ? s_dragFiles : s_dragText;
                WriteInBackground(args[1].Int, asked);
                break;
            case 2: // cancelled: let go where nothing took it, or given up
                EndDragOut(DragOutResult.Cancelled);
                break;
            case 4: // dnd_finished
                EndDragOut(ResultOf(s_dragAction));
                break;
            case 5: // action(the one chosen)
                s_dragAction = args[0].Unsigned;
                break;
            default:
                break;
        }
    }

    private static void EndDragOut(DragOutResult result)
    {
        const uint DestroySource = 1;
        Action<DragOutResult>? ended = s_dragEnded;
        Wl.Destroy(s_dragSource, DestroySource);
        (s_dragSource, s_dragEnded, s_dragFiles, s_dragText) = (0, null, [], []);
        ended?.Invoke(result);
    }

    // What a drop on one of our windows holds. Our own drag's is taken from here: through the pipe, this thread would
    // wait for what only it can write. Another app's may come while ours is still being taken by a slow one.
    private static byte[] ReceiveDrop(nint offer, string type)
    {
        if (!IsOwnDrag(s_dragSource != 0, Offers.GetValueOrDefault(offer)))
        {
            return Receive(offer, type);
        }

        return type == UriList.Type ? s_dragFiles : s_dragText;
    }

    /// <summary>Whether what's dropped is our own drag, going on and offered with these types.</summary>
    internal static bool IsOwnDrag(bool dragging, List<string>? types) =>
        dragging && types != null && types.Contains(OwnDrag);
}
