using System.Text;

namespace CushtyUI.Platform.Linux;

/// <summary>Files as Linux apps copy and drop them: a list of addresses, one a line (RFC 2483).</summary>
internal static class UriList
{
    public const string Type = "text/uri-list";

    /// <summary>The paths of the local files in the list, without its comments and other addresses.</summary>
    public static List<string> Files(byte[]? list)
    {
        var paths = new List<string>();
        foreach (string line in Encoding.UTF8.GetString(list ?? []).Split('\n'))
        {
            string address = line.Trim();
            bool isFile = address.StartsWith("file://", StringComparison.Ordinal);
            if (isFile && Uri.TryCreate(address, UriKind.Absolute, out Uri? file))
            {
                paths.Add(file.LocalPath);
            }
        }

        return paths;
    }
}
