using System.Text;

namespace GpuCs.Platform.Sdl3;

/// <summary>
/// Opens web and mail links in the desktop's browser or mail app, through SDL_OpenURL. Anything else is refused
/// (<see cref="GpuCs.Platform.Links.CanOpen"/>): the desktop would run the program a file or share names.
/// </summary>
public static unsafe class SdlUrls
{
    public static bool Open(string url)
    {
        if (!GpuCs.Platform.Links.CanOpen(url)) return false;
        int n = Encoding.UTF8.GetByteCount(url);
        byte[] bytes = new byte[n + 1];
        Encoding.UTF8.GetBytes(url, bytes);
        fixed (byte* p = bytes) return Sdl.SDL_OpenURL(p) != 0;
    }
}
