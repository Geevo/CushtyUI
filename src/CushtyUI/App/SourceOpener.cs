using System.Diagnostics;

namespace CushtyUI;

/// <summary>
/// Opens an app's source at a line, for the inspector: in the command <c>CUSHTY_EDITOR</c> names, with <c>{file}</c>
/// and <c>{line}</c> in it (<c>rider --line {line} {file}</c>), else in VS Code where <c>code</c> is on the path, else
/// the file in the system's app for it.
/// </summary>
internal static class SourceOpener
{
    /// <summary>
    /// Opens <paramref name="file"/> at <paramref name="line"/>; says what it did, or why it couldn't.
    /// </summary>
    public static string Open(string file, int line)
    {
        if (!File.Exists(file))
        {
            return $"{Path.GetFileName(file)} isn't on this machine";
        }

        try
        {
            if (Environment.GetEnvironmentVariable("CUSHTY_EDITOR") is { Length: > 0 } command)
            {
                string[] words = Words(command);
                string program = OnPath(words[0]) ?? words[0];
                var start = new ProcessStartInfo(program) { UseShellExecute = false };
                foreach (string word in words.AsSpan(1))
                {
                    start.ArgumentList.Add(word.Replace("{file}", file).Replace("{line}", line.ToString()));
                }

                Process.Start(start)?.Dispose();
                return $"Opened in {Path.GetFileNameWithoutExtension(program)}";
            }

            if (OnPath("code") is { } code)
            {
                var start = new ProcessStartInfo(code) { UseShellExecute = false, CreateNoWindow = true };
                start.ArgumentList.Add("--goto");
                start.ArgumentList.Add($"{file}:{line}");
                Process.Start(start)?.Dispose();
                return "Opened in VS Code";
            }

            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true })?.Dispose();
            return $"Opened the file; line {line} (set CUSHTY_EDITOR to go to it)";
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return $"Couldn't open it: {error.Message}";
        }
    }

    // A command's words, a quoted one kept whole: "C:\Program Files\Editor\editor.exe" --line {line} {file}.
    private static string[] Words(string command)
    {
        var words = new List<string>();
        var word = new System.Text.StringBuilder();
        bool quoted = false;
        foreach (char character in command)
        {
            if (character == '"')
            {
                quoted = !quoted;
            }
            else if (character == ' ' && !quoted)
            {
                if (word.Length > 0)
                {
                    words.Add(word.ToString());
                    word.Clear();
                }
            }
            else
            {
                word.Append(character);
            }
        }

        if (word.Length > 0)
        {
            words.Add(word.ToString());
        }

        return [.. words];
    }

    // A program found on the path, with the extensions Windows runs it by (code is code.cmd there); null if none.
    private static string? OnPath(string program)
    {
        if (Path.IsPathRooted(program))
        {
            return File.Exists(program) ? program : null;
        }

        string[] extensions = OperatingSystem.IsWindows() ? [".exe", ".cmd", ".bat", ""] : [""];
        foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            foreach (string extension in extensions)
            {
                string candidate = Path.Combine(folder, program + extension);
                if (folder.Length > 0 && File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }
}
