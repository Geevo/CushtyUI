using System.Runtime.InteropServices;

namespace CushtyUI.Hosting;

// The language the person reads, as their system says, without .NET's culture (invariant globalisation hides it):
// CUSHTY_LANG if set (to try an app in a language without changing the system's), then Windows' first preferred UI
// language, macOS's first preferred language, elsewhere LANGUAGE, LC_ALL, LC_MESSAGES or LANG as POSIX orders them.
internal static partial class SystemLanguage
{
    private const uint LanguageNames = 0x8; // MUI_LANGUAGE_NAME: tags (fr-FR), not numbers
    private const uint Utf8 = 0x08000100; // kCFStringEncodingUTF8

    // A tag such as fr-FR, or null where the system says none (C, POSIX) or can't be asked.
    public static string? Read()
    {
        if (Tag(Environment.GetEnvironmentVariable("CUSHTY_LANG")) is string asked)
        {
            return asked;
        }

        if (OperatingSystem.IsWindows())
        {
            return ReadWindows();
        }

        // An app started from the Finder has no LANG: the person's languages are in their preferences.
        if (OperatingSystem.IsMacOS() && ReadMac() is string mac)
        {
            return mac;
        }

        foreach (string variable in (ReadOnlySpan<string>)["LANGUAGE", "LC_ALL", "LC_MESSAGES", "LANG"])
        {
            if (Tag(Environment.GetEnvironmentVariable(variable)) is string tag)
            {
                return tag;
            }
        }

        return null;
    }

    // "fr_CA.UTF-8@euro", or LANGUAGE's "fr_CA:fr:en": fr-CA. C and POSIX are no language.
    internal static string? Tag(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        ReadOnlySpan<char> tag = value.AsSpan().Trim();
        int end = tag.IndexOfAny(":.@");
        if (end >= 0)
        {
            tag = tag[..end];
        }

        if (tag.IsEmpty || tag is "C" || tag is "POSIX")
        {
            return null;
        }

        return tag.ToString().Replace('_', '-');
    }

    private static unsafe string? ReadWindows()
    {
        uint count;
        uint length = 256;
        char* names = stackalloc char[(int)length];
        if (!GetUserPreferredUILanguages(LanguageNames, &count, names, &length) || count == 0)
        {
            return null;
        }

        // A list of tags, each ended by a 0: the first is the one the person put first.
        var first = new ReadOnlySpan<char>(names, (int)length);
        int end = first.IndexOf('\0');
        return end > 0 ? first[..end].ToString() : null;
    }

    // CFLocaleCopyPreferredLanguages: the languages in the person's order, as tags (fr-CA).
    private static unsafe string? ReadMac()
    {
        nint languages = CFLocaleCopyPreferredLanguages();
        if (languages == 0)
        {
            return null;
        }

        try
        {
            if (CFArrayGetCount(languages) == 0)
            {
                return null;
            }

            byte* tag = stackalloc byte[64];
            return CFStringGetCString(CFArrayGetValueAtIndex(languages, 0), tag, 64, Utf8)
                ? Tag(new string((sbyte*)tag))
                : null;
        }
        finally
        {
            CFRelease(languages);
        }
    }

    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    [LibraryImport(CoreFoundation)]
    private static partial nint CFLocaleCopyPreferredLanguages();

    [LibraryImport(CoreFoundation)]
    private static partial nint CFArrayGetCount(nint array);

    [LibraryImport(CoreFoundation)]
    private static partial nint CFArrayGetValueAtIndex(nint array, nint index);

    [LibraryImport(CoreFoundation)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static unsafe partial bool CFStringGetCString(nint text, byte* buffer, nint size, uint encoding);

    [LibraryImport(CoreFoundation)]
    private static partial void CFRelease(nint value);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetUserPreferredUILanguages(uint flags, uint* count, char* names, uint* length);
}
