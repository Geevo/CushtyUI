using System.Globalization;
using CushtyUI.Platform;

namespace CushtyUI.Hosting;

// The commands that make a video: record, zoom, and the over= of move and type.
public static partial class HeadlessScript
{
    // record <file.mp4 | folder> [fps=60] [blur=1] [sound=<file>], or record stop.
    private static void Record(HeadlessHost root, HeadlessHost host, List<string> words, TextWriter output)
    {
        int fps = (int)(TakeSetting(words, "fps") ?? 60);
        int blur = (int)(TakeSetting(words, "blur") ?? 1);
        string? sound = TakeText(words, "sound");
        string path = words[Arg(words, 1)];
        NothingFrom(words, 2);
        if (path != "stop")
        {
            host.Record(path, fps, blur, sound);
            return;
        }

        if (root.RecordingNow is null)
        {
            throw new InvalidOperationException("nothing is being recorded: record demo.mp4 starts it");
        }

        StopRecording(root, output);
    }

    // Ends the recording if there is one, by record stop or as the script ends.
    private static void StopRecording(HeadlessHost root, TextWriter output)
    {
        if (root.RecordingNow is not { } recording)
        {
            return;
        }

        recording.Dispose();
        output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"saved {recording.Seconds:0.##} s, {recording.Frames} frames of {recording.Width}x{recording.Height}, ")
                + $"to {Path.GetFullPath(recording.Path)}");
    }

    // The script is over, whether or not it said record stop; the video is finished, and a failure to is the script's.
    private static bool FinishRecording(HeadlessHost root, TextWriter output)
    {
        try
        {
            StopRecording(root, output);
            return true;
        }
        catch (InvalidOperationException error)
        {
            output.WriteLine($"error: {error.Message}");
            return false;
        }
    }

    // zoom "name" [role] [times] [over=], or zoom out [over=].
    private static void Zoom(HeadlessHost root, List<string> words)
    {
        Recording recording = root.RecordingNow
            ?? throw new InvalidOperationException("zoom moves a recording's camera: record demo.mp4 first");
        double over = TakeSetting(words, "over") ?? Recording.ZoomSeconds;
        if (words.Count == 2 && words[1] == "out")
        {
            recording.ZoomOut(over);
            return;
        }

        string name = words[Arg(words, 1)];
        float? times = null;
        if (words.Count > 2 && words[^1] is [(>= '0' and <= '9') or '.', ..])
        {
            times = Num(words[^1]);
            words.RemoveAt(words.Count - 1);
        }

        recording.Zoom(name, times, LastRoleAt(words, 2), over);
    }

    // move or hover: "name" [role], or x y, there at once, or in over= seconds; a recording's pointer always travels.
    private static void MovePointer(HeadlessHost host, List<string> words)
    {
        double? over = TakeSetting(words, "over");
        if (StartsAtPoint(words))
        {
            NothingFrom(words, 3);
            host.MoveTo(Num(words[1]), Num(words[2]), over);
        }
        else
        {
            (float x, float y) = HeadlessHost.MiddleOf(host.Reach(words[Arg(words, 1)], LastRoleAt(words, 2)));
            host.MoveTo(x, y, over);
        }

        host.Settle();
    }

    // A word such as over=1.2 after the command's first argument: the last one, taken off the words; null if there is
    // none.
    private static float? TakeSetting(List<string> words, string name) =>
        TakeText(words, name) is { } value ? Num(value) : null;

    private static string? TakeText(List<string> words, string name)
    {
        int index = words.FindLastIndex(word => IsSetting(word, name));
        if (index <= 0)
        {
            return null;
        }

        string value = words[index][(name.Length + 1)..];
        words.RemoveAt(index);
        return value;
    }

    private static bool IsSetting(string word, string name) =>
        word.Length > name.Length && word[name.Length] == '=' && word.StartsWith(name, StringComparison.Ordinal);
}
