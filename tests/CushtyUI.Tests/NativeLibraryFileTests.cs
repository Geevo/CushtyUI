using System.Runtime.InteropServices;
using CushtyUI.Interop;

namespace CushtyUI.Tests;

/// <summary>
/// Each handle CushtyNative gives a DllImport resolver holds its own reference to the library. NativeAOT frees the
/// handle of a resolver that lost a race to fix up an import, and with one handle shared between calls that freed
/// the only reference: the plain NativeAOT build crashed in dlsym at start.
/// </summary>
public partial class NativeLibraryFileTests
{
    private const int LoadLazily = 0x1;
    private const int OnlyIfLoaded = 0x4;

    [LibraryImport("libc.so.6", EntryPoint = "dlopen", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint OpenLibrary(string file, int mode);

    [Test]
    public async Task FreeingOneHandleLeavesTheLibraryLoaded()
    {
        string bundled = Path.Combine(AppContext.BaseDirectory, CushtyNative.FileName);
        if (!OperatingSystem.IsLinux() || !File.Exists(bundled))
        {
            Skip.Test("needs CushtyUI's shared native library on Linux");
        }

        // A copy at its own path is a library of its own to the loader, so freeing it touches nothing else here.
        string copy = Path.Combine(Path.GetTempPath(), $"cushtyui-native-{Environment.ProcessId}.so");
        File.Copy(bundled, copy, overwrite: true);
        try
        {
            var library = new NativeLibraryFile(copy);
            await Assert.That(library.TryLoad(out nint first)).IsTrue();
            await Assert.That(library.TryLoad(out nint second)).IsTrue();

            // What NativeAOT does with the handle of the thread that lost the race.
            NativeLibrary.Free(first);

            nint stillLoaded = OpenLibrary(copy, LoadLazily | OnlyIfLoaded);
            if (stillLoaded != 0)
            {
                NativeLibrary.Free(stillLoaded);
                NativeLibrary.Free(second);
            }

            await Assert.That(stillLoaded).IsNotEqualTo(0)
                .Because("freeing one resolver's handle unloaded the library the other still uses");
        }
        finally
        {
            File.Delete(copy);
        }
    }
}
