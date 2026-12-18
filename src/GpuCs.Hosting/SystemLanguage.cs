using System.Runtime.InteropServices;

namespace GpuCs.Hosting;

// The language the person reads, as their system says, without .NET's culture (invariant globalisation hides it):
// Windows' first preferred UI language, elsewhere LANGUAGE, LC_ALL, LC_MESSAGES or LANG as POSIX orders them.
internal static partial class SystemLanguage
{
    private const uint LanguageNames = 0x8; // MUI_LANGUAGE_NAME: tags (fr-FR), not numbers

    // A tag such as fr-FR, or null where the system says none (C, POSIX) or can't be asked.
    public static string? Read()
    {
        if (OperatingSystem.IsWindows())
        {
            return ReadWindows();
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

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetUserPreferredUILanguages(uint flags, uint* count, char* names, uint* length);
}
