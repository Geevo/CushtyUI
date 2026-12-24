using System.Runtime.InteropServices;

// Windows' own DLLs (ole32, for the spelling service) load from System32 only: not from the app's folder, the current
// directory or PATH, where a planted copy would be taken first. CushtyUI's own library is found by its resolver, by
// full path, before this applies.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
