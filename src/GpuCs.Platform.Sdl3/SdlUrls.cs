using System.Text;

namespace GpuCs.Platform.Sdl3;

/// <summary>Opens links in the desktop's browser (or the app a mailto or file belongs to), through SDL_OpenURL.</summary>
public static unsafe class SdlUrls
{
    public static bool Open(string url)
    {
        if (url.Length == 0 || url.Contains('\0')) return false;
        int n = Encoding.UTF8.GetByteCount(url);
        byte[] bytes = new byte[n + 1];
        Encoding.UTF8.GetBytes(url, bytes);
        fixed (byte* p = bytes) return Sdl.SDL_OpenURL(p) != 0;
    }
}
