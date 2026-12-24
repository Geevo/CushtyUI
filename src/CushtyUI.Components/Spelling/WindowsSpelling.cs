using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace CushtyUI.Text;

/// <summary>
/// Windows' own spelling service (ISpellChecker, the dictionaries Settings › Language installs), which keeps no
/// Hunspell files: <see cref="SpellChecker"/> asks it for a language it has no dictionary file for. Its COM calls go
/// straight through the vtables, so a check allocates nothing. Made and used on the thread that checks (the app's).
/// </summary>
internal sealed unsafe partial class WindowsSpelling : IDisposable
{
    private static readonly Guid FactoryClass = new("7AB36653-1796-484B-BDFA-E74F1DB7C1DC");
    private static readonly Guid FactoryInterface = new("8E018A9D-2415-4677-BF08-794EA61F94BB");

    private const int Ok = 0;
    private const int ApartmentThreaded = 2;
    private const int InProcessServer = 1;

    // ISpellCheckerFactory: IsSupported, CreateSpellChecker. ISpellChecker: Check, Suggest. The enumerators' Next.
    private const int IsSupportedSlot = 4, CreateSlot = 5;
    private const int CheckSlot = 4, SuggestSlot = 5;
    private const int NextSlot = 3;

    private nint _checker;

    private WindowsSpelling(nint checker) => _checker = checker;

    /// <summary>
    /// A checker for <paramref name="language"/> ("en_GB", or the language alone where the service has no "en-GB"),
    /// or null where the service has no such language or isn't there (Windows before 8, a server without it).
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static WindowsSpelling? TryCreate(string language)
    {
        _ = CoInitializeEx(0, ApartmentThreaded); // already initialized on this thread is fine
        nint factory;
        Guid factoryClass = FactoryClass, factoryInterface = FactoryInterface;
        if (CoCreateInstance(&factoryClass, 0, InProcessServer, &factoryInterface, &factory) != Ok || factory == 0)
        {
            return null;
        }

        try
        {
            string tag = language.Replace('_', '-');
            int cut = tag.IndexOf('-');
            string[] candidates = cut > 0 ? [tag, tag[..cut]] : [tag];
            foreach (string candidate in candidates)
            {
                if (Supported(factory, candidate) && Create(factory, candidate) is nint checker and not 0)
                {
                    return new WindowsSpelling(checker);
                }
            }

            return null;
        }
        finally
        {
            Release(factory);
        }
    }

    private static bool Supported(nint factory, string tag)
    {
        int supported = 0;
        fixed (char* text = tag)
        {
            var isSupported = (delegate* unmanaged[Stdcall]<nint, char*, int*, int>)Slot(factory, IsSupportedSlot);
            return isSupported(factory, text, &supported) == Ok && supported != 0;
        }
    }

    private static nint Create(nint factory, string tag)
    {
        nint checker = 0;
        fixed (char* text = tag)
        {
            var create = (delegate* unmanaged[Stdcall]<nint, char*, nint*, int>)Slot(factory, CreateSlot);
            return create(factory, text, &checker) == Ok ? checker : 0;
        }
    }

    /// <summary>True if the service finds nothing wrong with <paramref name="word"/>. Allocates nothing.</summary>
    public bool Check(ReadOnlySpan<char> word)
    {
        if (_checker == 0 || word.IsEmpty || word.Length > 255)
        {
            return true;
        }

        Span<char> text = stackalloc char[word.Length + 1];
        word.CopyTo(text);
        text[word.Length] = '\0';
        nint errors = 0;
        fixed (char* chars = text)
        {
            var check = (delegate* unmanaged[Stdcall]<nint, char*, nint*, int>)Slot(_checker, CheckSlot);
            if (check(_checker, chars, &errors) != Ok || errors == 0)
            {
                return true;
            }
        }

        nint error = 0;
        var next = (delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(errors, NextSlot);
        bool wrong = next(errors, &error) == Ok && error != 0;
        if (error != 0)
        {
            Release(error);
        }

        Release(errors);
        return !wrong;
    }

    /// <summary>Up to <paramref name="max"/> words the service suggests for <paramref name="word"/>, best
    /// first.</summary>
    public string[] Suggest(ReadOnlySpan<char> word, int max)
    {
        if (_checker == 0 || word.IsEmpty || max <= 0)
        {
            return [];
        }

        string text = word.ToString();
        nint strings = 0;
        fixed (char* chars = text)
        {
            var suggest = (delegate* unmanaged[Stdcall]<nint, char*, nint*, int>)Slot(_checker, SuggestSlot);
            if (suggest(_checker, chars, &strings) != Ok || strings == 0)
            {
                return [];
            }
        }

        var found = new List<string>();
        var next = (delegate* unmanaged[Stdcall]<nint, uint, char**, uint*, int>)Slot(strings, NextSlot);
        while (found.Count < max)
        {
            char* suggestion = null;
            uint fetched = 0;
            if (next(strings, 1, &suggestion, &fetched) != Ok || fetched == 0 || suggestion == null)
            {
                break;
            }

            found.Add(new string(suggestion));
            Marshal.FreeCoTaskMem((nint)suggestion);
        }

        Release(strings);
        return [.. found];
    }

    public void Dispose()
    {
        if (_checker != 0)
        {
            Release(_checker);
            _checker = 0;
        }
    }

    private static nint Slot(nint instance, int slot) => (*(nint**)instance)[slot];

    private static void Release(nint instance) =>
        ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(instance, 2))(instance);

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint reserved, int model);

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(Guid* type, nint outer, int context, Guid* iid, nint* instance);
}
