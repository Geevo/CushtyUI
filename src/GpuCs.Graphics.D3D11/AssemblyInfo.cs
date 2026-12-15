using System.Runtime.InteropServices;

// Windows' own DLLs load from System32 only, where a planted copy elsewhere would be taken first.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
