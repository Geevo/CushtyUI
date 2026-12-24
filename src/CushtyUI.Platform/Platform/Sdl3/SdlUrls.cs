using System.Text;

namespace CushtyUI.Platform.Sdl3;

/// <summary>
/// Opens web and mail links in the desktop's browser or mail app, through SDL_OpenURL. Anything else is refused
/// (<see cref="Links.CanOpen"/>): the desktop would run the program a file or share names.
/// </summary>
internal static unsafe class SdlUrls
{
    public static bool Open(string url)
    {
        if (!Links.CanOpen(url))
        {
            return false;
        }

        int length = Encoding.UTF8.GetByteCount(url);
        byte[] bytes = new byte[length + 1];
        Encoding.UTF8.GetBytes(url, bytes);
        fixed (byte* utf8 = bytes)
        {
            return Sdl.SDL_OpenURL(utf8) != 0;
        }
    }
}
