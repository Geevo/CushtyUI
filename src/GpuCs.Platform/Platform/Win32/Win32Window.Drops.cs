using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GpuCs.Platform.Win32;

/// <summary>
/// Files and text dragged in from other apps: the window is an OLE drop target (IDropTarget), which needs the thread to
/// be a single-threaded apartment, as the desktop host's is. Each drag is DropBegin, DropPosition as it moves, then
/// DropFile or DropText for what's dropped and DropComplete, or DropComplete alone when it leaves.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed unsafe partial class Win32Window
{
    private const ushort HDrop = 15; // CF_HDROP
    private const ushort UnicodeTextFormat = 13; // CF_UNICODETEXT
    private const uint EffectNone = 0, EffectCopy = 1;
    private const uint ContentAspect = 1; // DVASPECT_CONTENT
    private const uint GlobalMedium = 1; // TYMED_HGLOBAL
    private const int GetDataSlot = 3, QueryGetDataSlot = 5; // IDataObject

    [StructLayout(LayoutKind.Sequential)]
    private struct FormatEtc
    {
        public ushort Format;
        public nint TargetDevice;
        public uint Aspect;
        public int Index;
        public uint Medium;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StorageMedium
    {
        public uint Medium;
        public nint Handle;
        public nint ReleaseOwner;
    }

    // The COM object Windows holds: its table of methods, and the window it drops into.
    [StructLayout(LayoutKind.Sequential)]
    private struct DropTarget
    {
        public nint* Methods;
        public nint Window;
        public int References;
    }

    private static nint* s_dropMethods;
    private DropTarget* _dropTarget;
    private bool _dropAccepted; // the drag holds files or text

    // Registers the window as a drop target, where the thread can take one.
    private void StartDrops()
    {
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA || OleInitialize(0) < 0)
        {
            return;
        }

        if (s_dropMethods == null)
        {
            s_dropMethods = (nint*)NativeMemory.Alloc((nuint)(7 * sizeof(nint)));
            s_dropMethods[0] = (nint)(delegate* unmanaged<DropTarget*, Guid*, nint*, int>)&QueryInterface;
            s_dropMethods[1] = (nint)(delegate* unmanaged<DropTarget*, uint>)&AddReference;
            s_dropMethods[2] = (nint)(delegate* unmanaged<DropTarget*, uint>)&ReleaseReference;
            s_dropMethods[3] = (nint)(delegate* unmanaged<DropTarget*, nint, uint, long, uint*, int>)&DragEnter;
            s_dropMethods[4] = (nint)(delegate* unmanaged<DropTarget*, uint, long, uint*, int>)&DragOver;
            s_dropMethods[5] = (nint)(delegate* unmanaged<DropTarget*, int>)&DragLeave;
            s_dropMethods[6] = (nint)(delegate* unmanaged<DropTarget*, nint, uint, long, uint*, int>)&Drop;
        }

        _dropTarget = (DropTarget*)NativeMemory.AllocZeroed((nuint)sizeof(DropTarget));
        _dropTarget->Methods = s_dropMethods;
        _dropTarget->Window = _hwnd;
        _dropTarget->References = 1;
        if (RegisterDragDrop(_hwnd, _dropTarget) < 0)
        {
            NativeMemory.Free(_dropTarget);
            _dropTarget = null;
        }
    }

    private void StopDrops()
    {
        if (_dropTarget == null)
        {
            return;
        }

        RevokeDragDrop(_hwnd); // Windows lets go of its reference
        _dropTarget->Window = 0;
        if (--_dropTarget->References == 0)
        {
            NativeMemory.Free(_dropTarget);
        }

        _dropTarget = null;
    }

    private static Win32Window? DropWindow(DropTarget* target) =>
        OpenWindows.TryGetValue(target->Window, out Win32Window? window) ? window : null;

    [UnmanagedCallersOnly]
    private static int QueryInterface(DropTarget* target, Guid* interfaceId, nint* result)
    {
        const int NoInterface = unchecked((int)0x80004002);
        var unknown = new Guid("00000000-0000-0000-C000-000000000046");
        var dropTarget = new Guid("00000122-0000-0000-C000-000000000046");
        if (*interfaceId == unknown || *interfaceId == dropTarget)
        {
            *result = (nint)target;
            target->References++;
            return 0;
        }

        *result = 0;
        return NoInterface;
    }

    [UnmanagedCallersOnly]
    private static uint AddReference(DropTarget* target) => (uint)++target->References;

    [UnmanagedCallersOnly]
    private static uint ReleaseReference(DropTarget* target)
    {
        int left = --target->References;
        if (left == 0)
        {
            NativeMemory.Free(target);
        }

        return (uint)Math.Max(left, 0);
    }

    [UnmanagedCallersOnly]
    private static int DragEnter(DropTarget* target, nint data, uint keys, long point, uint* effect)
    {
        Win32Window? window = DropWindow(target);
        *effect = EffectNone;
        if (window != null && (window._children == null || !window._children.DragEnter(data, keys, point, effect)))
        {
            window.EnterDrop(data, point, effect);
        }

        return 0;
    }

    [UnmanagedCallersOnly]
    private static int DragOver(DropTarget* target, uint keys, long point, uint* effect)
    {
        Win32Window? window = DropWindow(target);
        *effect = EffectNone;
        if (window != null && (window._children == null || !window._children.DragOver(keys, point, effect)))
        {
            window.OverDrop(point, effect);
        }

        return 0;
    }

    [UnmanagedCallersOnly]
    private static int DragLeave(DropTarget* target)
    {
        Win32Window? window = DropWindow(target);
        if (window != null && (window._children == null || !window._children.DragLeave()))
        {
            window.LeaveDrop();
        }

        return 0;
    }

    [UnmanagedCallersOnly]
    private static int Drop(DropTarget* target, nint data, uint keys, long point, uint* effect)
    {
        Win32Window? window = DropWindow(target);
        *effect = EffectNone;
        if (window != null && (window._children == null || !window._children.Drop(data, keys, point, effect)))
        {
            window.DropHere(data, point, effect);
        }

        return 0;
    }

    // A drag came over the window: the app hears of it if it holds files or text.
    private void EnterDrop(nint data, long point, uint* effect)
    {
        _dropAccepted = Has(data, HDrop) || Has(data, UnicodeTextFormat);
        *effect = _dropAccepted ? EffectCopy : EffectNone;
        if (_dropAccepted)
        {
            Enqueue(new PlatformEvent { Kind = PlatformEventKind.DropBegin, WindowId = Id });
            EnqueueDropAt(PlatformEventKind.DropPosition, point);
        }
    }

    private void OverDrop(long point, uint* effect)
    {
        *effect = _dropAccepted ? EffectCopy : EffectNone;
        if (_dropAccepted)
        {
            EnqueueDropAt(PlatformEventKind.DropPosition, point);
        }
    }

    private void LeaveDrop()
    {
        if (_dropAccepted)
        {
            _dropAccepted = false;
            Enqueue(new PlatformEvent { Kind = PlatformEventKind.DropComplete, WindowId = Id });
        }
    }

    private void DropHere(nint data, long point, uint* effect)
    {
        if (!_dropAccepted)
        {
            return;
        }

        _dropAccepted = false;
        try
        {
            bool dropped = DropFiles(data, point) || DropText(data, point);
            *effect = dropped ? EffectCopy : EffectNone;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("[gpu-cs] drop: " + error.Message);
        }

        EnqueueDropAt(PlatformEventKind.DropComplete, point);
    }

    // A drop event at a point on the screen (POINTL: x in the low half, y in the high), in the window's logical px.
    private void EnqueueDropAt(PlatformEventKind kind, long point)
    {
        (float x, float y) = DropPoint(point);
        Enqueue(new PlatformEvent { Kind = kind, WindowId = Id, X = x, Y = y, Timestamp = Stopwatch.GetTimestamp() });
    }

    private (float X, float Y) DropPoint(long point)
    {
        var at = new NativePoint { X = (int)(point & 0xFFFFFFFF), Y = (int)(point >> 32) };
        Win32.ScreenToClient(_hwnd, &at);
        float scale = Scale;
        return (at.X / scale, at.Y / scale);
    }

    private static bool Has(nint data, ushort format)
    {
        var wanted = new FormatEtc { Format = format, Aspect = ContentAspect, Index = -1, Medium = GlobalMedium };
        return ((delegate* unmanaged[Stdcall]<nint, FormatEtc*, int>)Slot(data, QueryGetDataSlot))(data, &wanted) == 0;
    }

    private static nint Slot(nint instance, int slot) => (*(nint**)instance)[slot];

    // The global memory of one format of the drag, or false.
    private static bool TryGet(nint data, ushort format, out StorageMedium medium)
    {
        var wanted = new FormatEtc { Format = format, Aspect = ContentAspect, Index = -1, Medium = GlobalMedium };
        StorageMedium got;
        var getData = (delegate* unmanaged[Stdcall]<nint, FormatEtc*, StorageMedium*, int>)Slot(data, GetDataSlot);
        int status = getData(data, &wanted, &got);
        medium = got;
        return status == 0 && got.Handle != 0;
    }

    private bool DropFiles(nint data, long point)
    {
        if (!TryGet(data, HDrop, out StorageMedium medium))
        {
            return false;
        }

        (float x, float y) = DropPoint(point);
        long timestamp = Stopwatch.GetTimestamp();
        uint count = DragQueryFileW(medium.Handle, 0xFFFFFFFF, null, 0);
        char[] path = new char[260];
        for (uint i = 0; i < count; i++)
        {
            uint length = DragQueryFileW(medium.Handle, i, null, 0);
            if (path.Length <= length)
            {
                path = new char[length + 1];
            }

            fixed (char* buffer = path)
            {
                length = DragQueryFileW(medium.Handle, i, buffer, (uint)path.Length);
            }

            EnqueueText(PlatformEventKind.DropFile, path.AsSpan(0, (int)length), timestamp, x, y);
        }

        ReleaseStgMedium(&medium);
        return count > 0;
    }

    private bool DropText(nint data, long point)
    {
        if (!TryGet(data, UnicodeTextFormat, out StorageMedium medium))
        {
            return false;
        }

        char* text = (char*)Win32.GlobalLock(medium.Handle);
        if (text != null)
        {
            var chars = new ReadOnlySpan<char>(text, (int)(Win32.GlobalSize(medium.Handle) / 2));
            int end = chars.IndexOf('\0');
            (float x, float y) = DropPoint(point);
            EnqueueText(PlatformEventKind.DropText, end < 0 ? chars : chars[..end], Stopwatch.GetTimestamp(), x, y);
            Win32.GlobalUnlock(medium.Handle);
        }

        ReleaseStgMedium(&medium);
        return text != null;
    }

    [LibraryImport("ole32.dll")]
    private static partial int OleInitialize(nint reserved);

    [LibraryImport("ole32.dll")]
    private static partial int RegisterDragDrop(nint window, DropTarget* target);

    [LibraryImport("ole32.dll")]
    private static partial int RevokeDragDrop(nint window);

    [LibraryImport("ole32.dll")]
    private static partial void ReleaseStgMedium(StorageMedium* medium);

    [LibraryImport("shell32.dll")]
    private static partial uint DragQueryFileW(nint drop, uint index, char* file, uint length);
}
