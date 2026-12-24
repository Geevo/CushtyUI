using System.Runtime.InteropServices;

// Windows' own DLLs (d3d11, d3d12, dxgi, user32, dwmapi and the rest) load from System32 only: not from the app's
// folder, the current directory or PATH, where a planted copy of one not on Windows' known list would be taken first.
// CushtyUI's own libraries (SDL, and the tests' oracle) are found by their resolvers, by full path, before this
// applies; on Linux and macOS it only stops a library being looked for beside the assembly, and the system loader
// finds it by name.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
