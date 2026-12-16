using System.Runtime.InteropServices;

// Every import here is one of Windows' own libraries (ole32, for Windows' spelling), which lives in System32: without
// this, a file of that name beside the app would be loaded in its place.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
