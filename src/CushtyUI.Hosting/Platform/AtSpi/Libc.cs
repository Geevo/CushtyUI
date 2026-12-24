using System.Runtime.InteropServices;

namespace CushtyUI.Platform.AtSpi;

// What the bridge's watcher thread waits with: the bus's socket and an eventfd to wake it for Dispose.
internal static unsafe partial class Libc
{
    public const short PollIn = 1;
    public const short PollErr = 8;
    public const short PollHup = 16;
    public const short PollNval = 32;

    [StructLayout(LayoutKind.Sequential)]
    public struct PollFd
    {
        public int Fd; public short Events; public short Revents;
    }

    [LibraryImport("libc", SetLastError = true)]
    public static partial int poll(PollFd* fds, nuint count, int timeoutMs);

    [LibraryImport("libc", SetLastError = true)]
    public static partial int eventfd(uint initial, int flags);

    [LibraryImport("libc", SetLastError = true)]
    public static partial nint write(int fd, void* buffer, nuint count);

    [LibraryImport("libc", SetLastError = true)]
    public static partial nint read(int fd, void* buffer, nuint count);

    [LibraryImport("libc")]
    public static partial int close(int fd);
}
