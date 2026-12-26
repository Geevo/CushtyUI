using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using CushtyUI.Diagnostics;

namespace CushtyUI.Hosting.Filming;

/// <summary>Where a film's frames go: an MP4 file, or a folder of pictures.</summary>
internal abstract class FrameWriter
{
    public abstract void Write(RgbaImage frame);

    /// <summary>Returns once everything is written, and throws if it couldn't be.</summary>
    public abstract void Finish();

    public static FrameWriter For(string path, int width, int height, int fps)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string full = Path.GetFullPath(path);
        string extension = Path.GetExtension(full);
        if (extension.Length == 0)
        {
            return new PictureFolder(full);
        }

        return extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase)
            ? new Mp4File(full, width, height, fps)
            : throw new ArgumentException(
                $"A recording is an .mp4 file, or a folder (a name with no extension) of PNGs, not \"{extension}\".");
    }
}

/// <summary>One PNG a frame, <c>frame-00001.png</c> on, in place of an earlier recording's.</summary>
internal sealed class PictureFolder : FrameWriter
{
    private readonly string _folder;
    private int _frames;

    public PictureFolder(string folder)
    {
        _folder = folder;
        Directory.CreateDirectory(folder);
        foreach (string old in Directory.EnumerateFiles(folder, "frame-?????.png"))
        {
            File.Delete(old);
        }
    }

    public override void Write(RgbaImage frame)
    {
        _frames++;
        string name = string.Create(CultureInfo.InvariantCulture, $"frame-{_frames:00000}.png");
        Png.Save(frame, Path.Combine(_folder, name));
    }

    public override void Finish()
    {
    }
}

/// <summary>H.264 in an MP4, made by the ffmpeg on the PATH, which is given each frame as it is drawn.</summary>
internal sealed class Mp4File : FrameWriter
{
    private readonly string _path;
    private readonly Process _ffmpeg;
    private readonly Thread _listener; // to what ffmpeg says is wrong, so it never waits to be heard
    private string _errors = "";

    public Mp4File(string path, int width, int height, int fps, string encoder = "ffmpeg")
    {
        _path = path;
        string folder = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(folder))
        {
            throw new DirectoryNotFoundException($"There is no folder {folder} to record {Path.GetFileName(path)} to.");
        }

        var start = new ProcessStartInfo(encoder)
        {
            RedirectStandardInput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        string size = string.Create(CultureInfo.InvariantCulture, $"{width}x{height}");
        string rate = fps.ToString(CultureInfo.InvariantCulture);
        // The colours are said to be, and are, a screen's (BT.709); H.264 as players take it has an even size.
        string[] input = ["-f", "rawvideo", "-pix_fmt", "rgba", "-s", size, "-r", rate, "-i", "-"];
        string[] picture = ["-vf", "crop=trunc(iw/2)*2:trunc(ih/2)*2,scale=out_color_matrix=bt709"];
        string[] colours = ["-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709"];
        string[] output = ["-c:v", "libx264", "-crf", "16", "-pix_fmt", "yuv420p", "-movflags", "+faststart", path];
        foreach (string argument in (string[])["-y", "-loglevel", "error", .. input, .. picture, .. colours, .. output])
        {
            start.ArgumentList.Add(argument);
        }

        try
        {
            _ffmpeg = Process.Start(start)!;
        }
        catch (Win32Exception)
        {
            throw new InvalidOperationException(
                "Recording an .mp4 needs ffmpeg on the PATH, and there is none: install it, or record to a folder "
                    + "(a name with no extension) for a PNG a frame.");
        }

        _listener = new Thread(() => _errors = _ffmpeg.StandardError.ReadToEnd()) { IsBackground = true };
        _listener.Start();
    }

    public override void Write(RgbaImage frame)
    {
        try
        {
            _ffmpeg.StandardInput.BaseStream.Write(frame.Pixels);
        }
        catch (IOException)
        {
            throw Failed(); // it has gone, and said why
        }
    }

    public override void Finish()
    {
        try
        {
            _ffmpeg.StandardInput.Close();
        }
        catch (IOException)
        {
            throw Failed();
        }

        _ffmpeg.WaitForExit();
        if (_ffmpeg.ExitCode != 0)
        {
            throw Failed();
        }

        _ffmpeg.Dispose();
    }

    private InvalidOperationException Failed()
    {
        _listener.Join();
        return new InvalidOperationException($"ffmpeg couldn't write {_path}: {_errors.Trim()}");
    }
}
