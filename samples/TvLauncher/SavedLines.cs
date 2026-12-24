/// <summary>A small file of lines, kept between runs of the launcher.</summary>
public static class SavedLines
{
    /// <summary>The lines there are; null with no file yet, or nowhere to keep one.</summary>
    public static string[]? Read(string? path) =>
        path != null && File.Exists(path) ? File.ReadAllLines(path) : null;

    /// <summary>Written beside and moved over, so losing power halfway leaves the old lines.</summary>
    public static void Write(string? path, IEnumerable<string> lines)
    {
        if (path == null)
        {
            return;
        }

        try
        {
            string next = path + ".next";
            File.WriteAllLines(next, lines);
            File.Move(next, path, overwrite: true);
        }
        catch (IOException problem)
        {
            Console.Error.WriteLine($"{Path.GetFileName(path)} not saved: {problem.Message}");
        }
    }
}
