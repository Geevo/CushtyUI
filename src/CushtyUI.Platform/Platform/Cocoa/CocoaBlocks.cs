using System.Runtime.InteropServices;

namespace CushtyUI.Platform.Cocoa;

/// <summary>
/// Blocks, the closures Apple's newer calls answer through: made here for a completion handler called once, holding
/// an object of the app's, and called here when the system hands one over to be answered (a decision handler, held
/// till the app says).
/// <para>A block made here is a global one (BLOCK_IS_GLOBAL), which the system copies and releases as itself: it's
/// freed by the next one made after it was called, by when the call that took it is long over.</para>
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("macos")]
internal static unsafe class CocoaBlocks
{
    private const int IsGlobal = 1 << 28; // BLOCK_IS_GLOBAL
    private const int Size = 5 * 8; // isa, flags and reserved, invoke, descriptor, and the object held

    private static readonly List<nint> Spent = [];
    private static readonly nint CopySelector = Objc.Sel("copy");
    private static nint s_globalClass, s_descriptor;

    /// <summary>A block calling <paramref name="invoke"/> (the block, then its arguments), holding
    /// <paramref name="state"/> for <see cref="Take{T}"/>.</summary>
    public static nint Make(void* invoke, object state)
    {
        FreeSpent();
        if (s_globalClass == 0)
        {
            nint system = NativeLibrary.Load("/usr/lib/libSystem.B.dylib");
            s_globalClass = NativeLibrary.GetExport(system, "_NSConcreteGlobalBlock"); // its address is the class
            nint* descriptor = (nint*)NativeMemory.AllocZeroed(2 * 8);
            descriptor[1] = Size;
            s_descriptor = (nint)descriptor;
        }

        nint* block = (nint*)NativeMemory.AllocZeroed(Size);
        block[0] = s_globalClass;
        *(int*)(block + 1) = IsGlobal;
        block[2] = (nint)invoke;
        block[3] = s_descriptor;
        block[4] = GCHandle.ToIntPtr(GCHandle.Alloc(state));
        return (nint)block;
    }

    /// <summary>What a block made here holds, as it's called: the block is spent after.</summary>
    public static T? Take<T>(nint block)
        where T : class
    {
        nint* fields = (nint*)block;
        if (fields[4] == 0)
        {
            return null;
        }

        GCHandle handle = GCHandle.FromIntPtr(fields[4]);
        fields[4] = 0;
        var state = handle.Target as T;
        handle.Free();
        Spent.Add(block);
        return state;
    }

    private static void FreeSpent()
    {
        foreach (nint block in Spent)
        {
            NativeMemory.Free((void*)block);
        }

        Spent.Clear();
    }

    /// <summary>A block the system handed over, kept past the call (copied); <see cref="Objc.Release"/> lets go.
    /// </summary>
    public static nint Hold(nint block) => block == 0 ? 0 : Objc.Send(block, CopySelector);

    private static nint Invoke(nint block) => ((nint*)block)[2];

    /// <summary>Calls a block taking one word: a decision, an object or nil.</summary>
    public static void Answer(nint block, nint value)
    {
        if (block != 0)
        {
            ((delegate* unmanaged<nint, nint, void>)Invoke(block))(block, value);
        }
    }

    /// <summary>Calls a block taking two words: a disposition and a credential.</summary>
    public static void Answer(nint block, nint first, nint second)
    {
        if (block != 0)
        {
            ((delegate* unmanaged<nint, nint, nint, void>)Invoke(block))(block, first, second);
        }
    }
}
