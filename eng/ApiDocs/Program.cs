// Writes llms.txt and docs/api from the built libraries: dotnet run --project eng/ApiDocs (from anywhere in the
// repository). With --check it writes nothing and fails if a file it would write differs, or if llms.txt names a
// call no library has.
using GpuCs.ApiDocs;

string root = DocsWriter.FindRoot(Environment.CurrentDirectory);
bool check = args.Contains("--check");
IReadOnlyList<DocFile> files = DocsWriter.Write(root);
List<string> stale = DocsWriter.Stale(root, files);
if (check)
{
    foreach (string path in stale)
    {
        Console.WriteLine($"stale: {path}");
    }

    List<string> unknown = DocsWriter.UnknownCalls(root);
    foreach (string name in unknown)
    {
        Console.WriteLine($"unknown: {name}");
    }

    return stale.Count + unknown.Count == 0 ? 0 : 1;
}

foreach (DocFile file in files)
{
    string full = Path.Combine(root, file.Path);
    Directory.CreateDirectory(Path.GetDirectoryName(full)!);
    File.WriteAllText(full, file.Text);
}

foreach (string path in DocsWriter.Unwritten(root, files))
{
    File.Delete(Path.Combine(root, path));
}

Console.WriteLine(stale.Count == 0 ? "no change" : $"wrote {string.Join(", ", stale)}");
return 0;
