using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

// UI Automation's COM interfaces (Platform/Uia) are source-generated, which marshals VARIANTs (ComVariant) only with
// this on. The rest of Hosting's calls out are source-generated too, so none of them needs the runtime's marshalling.
[assembly: DisableRuntimeMarshalling]

// Windows' own DLLs (user32, uiautomationcore and the rest) load from System32 only: not from the app's folder, the
// current directory or PATH, where a planted copy of one not on Windows' known list would be taken first. On Linux it
// only stops a library (libc, for AT-SPI's socket) being looked for beside the assembly; the system loader finds it.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
