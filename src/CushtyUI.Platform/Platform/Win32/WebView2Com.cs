using System.Buffers;
using System.Runtime.InteropServices;

namespace CushtyUI.Platform.Win32;

/// <summary>
/// WebView2's COM, by hand: its calls go straight through the vtables (each slot numbered as WebView2.idl lays its
/// interface out, inherited methods first), and the handlers it calls back are objects of one method made here, each
/// holding the code it runs. Nothing is marshalled, so it's the same under NativeAOT as under the JIT. Used on the
/// app's thread, a single-threaded apartment.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal static unsafe partial class WebView2Com
{
    public const int Ok = 0;
    private const int NoInterface = unchecked((int)0x80004002);
    private static readonly Guid Unknown = new("00000000-0000-0000-C000-000000000046");
    private static nint* s_methods;

    /// <summary>A handler's code: the two values its Invoke is given (an error code and a result, or a sender and
    /// its event's arguments), and the result it gives back.</summary>
    public delegate int Invoked(nint first, nint second);

    // The object WebView2 holds: its methods, how many hold it, the code it runs and which interface it is.
    [StructLayout(LayoutKind.Sequential)]
    private struct Handler
    {
        public nint* Methods;
        public int References;
        public nint Code; // a GCHandle to the Invoked
        public Guid Interface;
    }

    /// <summary>
    /// A handler of interface <paramref name="iid"/> running <paramref name="code"/>, held once by the caller: pass
    /// it, then <see cref="Release"/> it, and WebView2 keeps it as long as it needs.
    /// </summary>
    public static nint NewHandler(in Guid iid, Invoked code)
    {
        if (s_methods == null)
        {
            s_methods = (nint*)NativeMemory.Alloc((nuint)(4 * sizeof(nint)));
            s_methods[0] = (nint)(delegate* unmanaged<Handler*, Guid*, nint*, int>)&QueryInterface;
            s_methods[1] = (nint)(delegate* unmanaged<Handler*, uint>)&AddReference;
            s_methods[2] = (nint)(delegate* unmanaged<Handler*, uint>)&ReleaseReference;
            s_methods[3] = (nint)(delegate* unmanaged<Handler*, nint, nint, int>)&Invoke;
        }

        var handler = (Handler*)NativeMemory.AllocZeroed((nuint)sizeof(Handler));
        handler->Methods = s_methods;
        handler->References = 1;
        handler->Code = GCHandle.ToIntPtr(GCHandle.Alloc(code));
        handler->Interface = iid;
        return (nint)handler;
    }

    [UnmanagedCallersOnly]
    private static int QueryInterface(Handler* handler, Guid* iid, nint* result)
    {
        if (*iid == Unknown || *iid == handler->Interface)
        {
            *result = (nint)handler;
            Interlocked.Increment(ref handler->References);
            return Ok;
        }

        *result = 0;
        return NoInterface;
    }

    [UnmanagedCallersOnly]
    private static uint AddReference(Handler* handler) => (uint)Interlocked.Increment(ref handler->References);

    [UnmanagedCallersOnly]
    private static uint ReleaseReference(Handler* handler)
    {
        int left = Interlocked.Decrement(ref handler->References);
        if (left == 0)
        {
            GCHandle.FromIntPtr(handler->Code).Free();
            NativeMemory.Free(handler);
        }

        return (uint)Math.Max(left, 0);
    }

    // An error code comes as a 32-bit HRESULT in a register of 64: its low half is it.
    [UnmanagedCallersOnly]
    private static int Invoke(Handler* handler, nint first, nint second)
    {
        try
        {
            return ((Invoked)GCHandle.FromIntPtr(handler->Code).Target!)(first, second);
        }
        catch (Exception error)
        {
            // Nothing may cross back into WebView2's frames: an app's handler that threw is reported and dropped.
            Console.Error.WriteLine("[cushtyui] web view: " + error);
            return Ok;
        }
    }

    public static nint Slot(nint instance, int slot) => (*(nint**)instance)[slot];

    public static void Release(nint instance)
    {
        if (instance != 0)
        {
            ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(instance, 2))(instance);
        }
    }

    public static void AddRef(nint instance) =>
        ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(instance, 1))(instance);

    /// <summary>The interface <paramref name="iid"/> of <paramref name="instance"/>, held, or 0 where it has none.
    /// </summary>
    public static nint Query(nint instance, in Guid iid)
    {
        nint result = 0;
        Guid wanted = iid;
        var query = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(instance, 0);
        return query(instance, &wanted, &result) == Ok ? result : 0;
    }

    // Calls by shape: the object, then what the slot takes.

    public static int Call(nint instance, int slot) =>
        ((delegate* unmanaged[Stdcall]<nint, int>)Slot(instance, slot))(instance);

    public static int CallInt(nint instance, int slot, int value) =>
        ((delegate* unmanaged[Stdcall]<nint, int, int>)Slot(instance, slot))(instance, value);

    public static int CallPointer(nint instance, int slot, nint value) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(instance, slot))(instance, value);

    public static int CallPointers(nint instance, int slot, nint first, nint second) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, nint, int>)Slot(instance, slot))(instance, first, second);

    /// <summary>Calls a slot taking a string, as a NUL-ended UTF-16 copy.</summary>
    public static int CallText(nint instance, int slot, string text)
    {
        fixed (char* chars = text)
        {
            return CallPointer(instance, slot, (nint)chars);
        }
    }

    /// <summary>Calls a slot taking a string, given as characters: copied with a NUL after, on the stack if short.
    /// </summary>
    public static int CallText(nint instance, int slot, ReadOnlySpan<char> text)
    {
        const int OnStack = 512;
        char[]? rented = text.Length < OnStack ? null : ArrayPool<char>.Shared.Rent(text.Length + 1);
        Span<char> copy = rented ?? stackalloc char[OnStack];
        text.CopyTo(copy);
        copy[text.Length] = '\0';
        try
        {
            fixed (char* chars = copy)
            {
                return CallPointer(instance, slot, (nint)chars);
            }
        }
        finally
        {
            if (rented != null)
            {
                ArrayPool<char>.Shared.Return(rented);
            }
        }
    }

    /// <summary>Calls a slot taking a string and a handler.</summary>
    public static int CallTextHandler(nint instance, int slot, string text, nint handler)
    {
        fixed (char* chars = text)
        {
            return CallPointers(instance, slot, (nint)chars, handler);
        }
    }

    /// <summary>A getter of a string: its value, freed after, or null when it failed.</summary>
    public static string? GetText(nint instance, int slot, string? known = null)
    {
        char* text = null;
        var get = (delegate* unmanaged[Stdcall]<nint, char**, int>)Slot(instance, slot);
        if (get(instance, &text) != Ok || text == null)
        {
            return null;
        }

        // The same text as one already held (the address again, as a page reloads): that one, with none made.
        ReadOnlySpan<char> read = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(text);
        string value = known != null && read.SequenceEqual(known) ? known : new string(read);
        Marshal.FreeCoTaskMem((nint)text);
        return value;
    }

    /// <summary>A getter of a BOOL, an enum or a UINT: its value, or <paramref name="fallback"/> when it failed.
    /// </summary>
    public static int GetInt(nint instance, int slot, int fallback = 0)
    {
        int value = fallback;
        var get = (delegate* unmanaged[Stdcall]<nint, int*, int>)Slot(instance, slot);
        return get(instance, &value) == Ok ? value : fallback;
    }

    /// <summary>A getter of an interface: it, held, or 0.</summary>
    public static nint GetPointer(nint instance, int slot)
    {
        nint value = 0;
        var get = (delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(instance, slot);
        return get(instance, &value) == Ok ? value : 0;
    }

    /// <summary>
    /// Adds an event handler (add_ slots take the handler and a token to remove it by, which closing the controller
    /// makes unneeded).
    /// </summary>
    public static void AddHandler(nint instance, int slot, in Guid iid, Invoked code)
    {
        nint handler = NewHandler(iid, code);
        long token = 0;
        var add = (delegate* unmanaged[Stdcall]<nint, nint, long*, int>)Slot(instance, slot);
        _ = add(instance, handler, &token);
        Release(handler);
    }
}
