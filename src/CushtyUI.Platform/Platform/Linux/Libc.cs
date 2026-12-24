using System.Runtime.InteropServices;

namespace CushtyUI.Platform.Linux;

/// <summary>The few calls of libc CushtyUI's own Linux windows need: waiting on descriptors, pipes and shared memory.
/// </summary>
internal static unsafe partial class Libc
{
    private const string Lib = "libc";
    public const short PollIn = 1, PollOut = 4;

    [LibraryImport(Lib, SetLastError = true)]
    public static partial int poll(PollFd* fds, nuint count, int timeout);

    [LibraryImport(Lib)]
    public static partial int eventfd(uint initial, int flags);

    [LibraryImport(Lib, SetLastError = true)]
    public static partial nint read(int fd, void* buffer, nuint count);

    [LibraryImport(Lib, SetLastError = true)]
    public static partial nint write(int fd, void* buffer, nuint count);

    [LibraryImport(Lib)]
    public static partial int close(int fd);

    [LibraryImport(Lib)]
    public static partial int pipe2(int* fds, int flags);

    [LibraryImport(Lib)]
    public static partial nint mmap(nint address, nuint length, int protection, int flags, int fd, nint offset);

    [LibraryImport(Lib)]
    public static partial int munmap(nint address, nuint length);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int memfd_create(string name, uint flags);

    [LibraryImport(Lib)]
    public static partial int ftruncate(int fd, long length);

    [LibraryImport(Lib)]
    public static partial void free(void* pointer);
}

[StructLayout(LayoutKind.Sequential)]
internal struct PollFd
{
    public int Fd;
    public short Events;
    public short Revents;
}
