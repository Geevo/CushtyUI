using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

// UI Automation's COM interfaces are source-generated, which marshals VARIANTs (ComVariant) only with this on.
[assembly: DisableRuntimeMarshalling]

// Windows' own DLLs (user32, dwmapi, uiautomationcore and the rest) load from System32 only: not from the app's
// folder, the current directory or PATH, where a planted copy of one not on Windows' known list would be taken
// first. gpu-cs's own libraries are found by their resolvers, by full path, before this applies; on Linux and macOS
// it only stops a library being looked for beside the assembly, and the system loader finds it by name.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
