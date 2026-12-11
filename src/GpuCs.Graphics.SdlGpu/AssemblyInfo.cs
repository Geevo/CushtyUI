using System.Runtime.InteropServices;

// Windows' own DLLs (d3d12 and dxgi, for the device held while SDL makes its own) load from System32 only: not from
// the app's folder, the current directory or PATH, where a planted copy would be taken first. SDL is found by its
// resolver, by full path, before this applies.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
