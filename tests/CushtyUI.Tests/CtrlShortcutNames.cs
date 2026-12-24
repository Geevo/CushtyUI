using System.Runtime.CompilerServices;
using CushtyUI.Platform;

namespace CushtyUI.Tests;

/// <summary>
/// The tests' pictures and the text they read are a PC's, "Ctrl+S", so on a Mac shortcuts are shown that way too. The
/// Mac's own are checked on every machine, through <see cref="KeyChord.FormatMac"/>.
/// </summary>
internal static class CtrlShortcutNames
{
    [ModuleInitializer]
    internal static void Start() => KeyChord.CtrlStyleOnMac = true;
}
