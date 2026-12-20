using System.Runtime.InteropServices;

namespace GpuCs.Platform.Cocoa;

// Dragging in from Finder and other apps (files and text), and out to them, through AppKit's dragging session.
public sealed unsafe partial class CocoaWindow
{
    private const nint DragCopy = 1, DragMove = 16; // NSDragOperationCopy, NSDragOperationMove
    private const string FileUrlType = "public.file-url", PlainTextType = "public.utf8-plain-text";

    private Action<DragOutResult>? _dragEnded;
    private DragOutActions _dragActions;

    private void RegisterDrops()
    {
        nint pool = Objc.PoolPush();
        nint* types = stackalloc nint[2];
        types[0] = Objc.String(FileUrlType);
        types[1] = Objc.String(PlainTextType);
        nint list = Objc.Send(Objc.Class("NSArray"), Sels.ArrayWithObjects, (nint)types, 2);
        Objc.Call(_view, Objc.Sel("registerForDraggedTypes:"), list);
        Objc.PoolPop(pool);
    }

    private static void AddDragging(nint type)
    {
        Objc.AddProtocol(type, "NSDraggingDestination");
        Objc.AddProtocol(type, "NSDraggingSource");
        Objc.AddMethod(type, "draggingEntered:", (delegate* unmanaged<nint, nint, nint, nint>)&DragEntered, "Q@:@");
        Objc.AddMethod(type, "draggingUpdated:", (delegate* unmanaged<nint, nint, nint, nint>)&DragUpdated, "Q@:@");
        Objc.AddMethod(type, "draggingExited:", (delegate* unmanaged<nint, nint, nint, void>)&DragExited, "v@:@");
        Objc.AddMethod(
            type, "performDragOperation:", (delegate* unmanaged<nint, nint, nint, byte>)&PerformDrag, "c@:@");
        Objc.AddMethod(
            type, "draggingSession:sourceOperationMaskForDraggingContext:",
            (delegate* unmanaged<nint, nint, nint, nint, nint>)&SourceMask, "Q@:@q");
        Objc.AddMethod(
            type, "draggingSession:endedAtPoint:operation:",
            (delegate* unmanaged<nint, nint, nint, NSPoint, nint, void>)&DragOutEnded, "v@:@{CGPoint=dd}Q");
    }

    private (float X, float Y) DragPoint(nint info)
    {
        NSPoint inWindow = Objc.SendPoint(info, Objc.Sel("draggingLocation"));
        NSPoint inView = Objc.SendPoint(_view, Sels.ConvertPointFromView, inWindow, 0);
        return ((float)inView.X, (float)inView.Y);
    }

    private void DropAt(PlatformEventKind kind, nint info)
    {
        (float x, float y) = DragPoint(info);
        Enqueue(new PlatformEvent { Kind = kind, X = x, Y = y });
    }

    [UnmanagedCallersOnly]
    private static nint DragEntered(nint self, nint selector, nint info)
    {
        if (ViewOf(self) is not { } window)
        {
            return 0;
        }

        window.DropAt(PlatformEventKind.DropBegin, info);
        window.DropAt(PlatformEventKind.DropPosition, info);
        return DragCopy;
    }

    [UnmanagedCallersOnly]
    private static nint DragUpdated(nint self, nint selector, nint info)
    {
        ViewOf(self)?.DropAt(PlatformEventKind.DropPosition, info);
        return DragCopy;
    }

    [UnmanagedCallersOnly]
    private static void DragExited(nint self, nint selector, nint info) =>
        ViewOf(self)?.Enqueue(PlatformEventKind.DropComplete);

    // The files, as paths, else the text; then the drop is complete.
    [UnmanagedCallersOnly]
    private static byte PerformDrag(nint self, nint selector, nint info)
    {
        if (ViewOf(self) is not { } window)
        {
            return 0;
        }

        nint pool = Objc.PoolPush();
        nint board = Objc.Send(info, Objc.Sel("draggingPasteboard"));
        nint items = Objc.Send(board, Objc.Sel("pasteboardItems"));
        bool any = false;
        nint count = items == 0 ? 0 : Objc.Send(items, Sels.Count);
        nint stringForType = Objc.Sel("stringForType:");
        for (nint i = 0; i < count; i++)
        {
            nint item = Objc.Send(items, Sels.ObjectAtIndex, i);
            nint address = Objc.Send(item, stringForType, Objc.String(FileUrlType));
            if (address != 0)
            {
                nint url = Objc.Send(Objc.Class("NSURL"), Objc.Sel("URLWithString:"), address);
                string path = url == 0 ? "" : Objc.Text(Objc.Send(url, Objc.Sel("path")));
                if (path.Length > 0)
                {
                    window.Pieces(PlatformEventKind.DropFile, path);
                    any = true;
                }
            }
        }

        if (!any && Objc.Send(board, stringForType, Objc.String(PlainTextType)) is not 0 and nint text)
        {
            window.Pieces(PlatformEventKind.DropText, Objc.Text(text));
        }

        Objc.PoolPop(pool);
        window.DropAt(PlatformEventKind.DropComplete, info);
        return 1;
    }

    // A dropped path or text, in pieces of PlatformEvent.MaxText, Continued on all but the last.
    private void Pieces(PlatformEventKind kind, string text)
    {
        int at = 0;
        do
        {
            var piece = new PlatformEvent { Kind = kind };
            at += Math.Max(piece.SetText(text.AsSpan(at)), 1);
            piece.Continued = at < text.Length;
            Enqueue(piece);
        }
        while (at < text.Length);
    }

    // ---- Out: the held press starts AppKit's dragging session ------------------------------------------------------

    public bool CanDragOut => true;

    public bool BeginDragOut(DragOutData data, Action<DragOutResult> ended)
    {
        if (_lastPress == 0 || !_leftHeld || (data.Files.Count == 0 && data.Text == null))
        {
            return false;
        }

        nint pool = Objc.PoolPush();
        int count = data.Files.Count > 0 ? data.Files.Count : 1;
        nint[] items = new nint[count];
        (float x, float y) = InView(_lastPress);
        var frame = new NSRect(x - 16, y - 16, 32, 32);
        nint setFrame = Objc.Sel("setDraggingFrame:contents:");
        for (int i = 0; i < count; i++)
        {
            nint writer = data.Files.Count > 0
                ? Objc.Send(Objc.Class("NSURL"), Objc.Sel("fileURLWithPath:"), Objc.String(data.Files[i]))
                : Objc.String(data.Text);
            nint item = Objc.Send(Objc.Class("NSDraggingItem"), Sels.Alloc);
            item = Objc.Send(item, Objc.Sel("initWithPasteboardWriter:"), writer);
            Objc.Call(item, setFrame, frame, 0);
            items[i] = Objc.Send(item, Sels.Autorelease);
        }

        nint list;
        fixed (nint* first = items)
        {
            list = Objc.Send(Objc.Class("NSArray"), Sels.ArrayWithObjects, (nint)first, count);
        }

        _dragEnded = ended;
        _dragActions = data.Actions;
        _leftHeld = false;
        nint session = Objc.Send(
            _view, Objc.Sel("beginDraggingSessionWithItems:event:source:"), list, _lastPress, _view);
        Objc.PoolPop(pool);
        if (session == 0)
        {
            _dragEnded = null;
            return false;
        }

        return true;
    }

    [UnmanagedCallersOnly]
    private static nint SourceMask(nint self, nint selector, nint session, nint context)
    {
        bool move = ViewOf(self) is { } window && window._dragActions.HasFlag(DragOutActions.Move);
        return move ? DragCopy | DragMove : DragCopy;
    }

    [UnmanagedCallersOnly]
    private static void DragOutEnded(nint self, nint selector, nint session, NSPoint point, nint operation)
    {
        if (ViewOf(self) is not { _dragEnded: { } ended } window)
        {
            return;
        }

        window._dragEnded = null;
        DragOutResult result = operation switch
        {
            DragMove => DragOutResult.Moved,
            0 => DragOutResult.Cancelled,
            _ => DragOutResult.Copied,
        };
        try
        {
            ended(result);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("[gpu-cs] drag out callback failed: " + error);
        }
    }
}
