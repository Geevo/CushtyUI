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

    public static FrameWriter For(string path, int width, int height, int fps, string? sound = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string? soundFile = sound is null ? null : Path.GetFullPath(sound);
        if (soundFile is not null && !File.Exists(soundFile))
        {
            throw new FileNotFoundException($"There is no sound file {soundFile}.", soundFile);
        }

        string full = Path.GetFullPath(path);
        string extension = Path.GetExtension(full);
        if (extension.Length == 0)
        {
            return sound is null
                ? new PictureFolder(full)
                : throw new ArgumentException("A folder of pictures has no sound: record to an .mp4 for it.");
        }

        return extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase)
            ? new Mp4File(full, width, height, fps, soundFile)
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
    private readonly string _path, _encoder;
    private readonly string? _sound;
    private readonly int _fps;
    private readonly Process _ffmpeg;
    private readonly Thread _listener; // to what ffmpeg says is wrong, so it never waits to be heard
    private string _errors = "";
    private int _frames;

    public Mp4File(string path, int width, int height, int fps, string? sound = null, string encoder = "ffmpeg")
    {
        (_path, _fps, _sound, _encoder) = (path, fps, sound, encoder);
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
        _frames++;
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
        if (_sound is not null && _frames > 0)
        {
            LayUnder(_sound);
        }
    }

    // How long the film is, and so where the sound fades, is known only now: the pictures are copied as they are into a
    // file with the sound, which takes the film's place. If it can't be made the film stays, silent.
    private void LayUnder(string sound)
    {
        const double FadeSeconds = 1;
        string together = _path + ".sound.mp4";
        double length = (double)_frames / _fps;
        double fade = Math.Min(FadeSeconds, length);
        string filter = string.Create(
            CultureInfo.InvariantCulture, $"apad,afade=t=out:st={length - fade:0.###}:d={fade:0.###}");
        string[] pictures = ["-i", _path, "-i", sound, "-map", "0:v", "-map", "1:a:0", "-c:v", "copy"];
        string[] audio = ["-af", filter, "-c:a", "aac", "-b:a", "192k"];
        string[] output =
            ["-t", length.ToString("0.###", CultureInfo.InvariantCulture), "-movflags", "+faststart", together];
        var start = new ProcessStartInfo(_encoder)
        {
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        string[] quiet = ["-y", "-nostdin", "-loglevel", "error"];
        foreach (string argument in (string[])[.. quiet, .. pictures, .. audio, .. output])
        {
            start.ArgumentList.Add(argument);
        }

        using Process ffmpeg = Process.Start(start)!;
        string errors = ffmpeg.StandardError.ReadToEnd();
        ffmpeg.WaitForExit();
        if (ffmpeg.ExitCode != 0)
        {
            File.Delete(together);
            throw new InvalidOperationException(
                $"ffmpeg couldn't lay {sound} under the film, which is at {_path} without it: {errors.Trim()}");
        }

        File.Move(together, _path, overwrite: true);
    }

    private InvalidOperationException Failed()
    {
        _listener.Join();
        return new InvalidOperationException($"ffmpeg couldn't write {_path}: {_errors.Trim()}");
    }
}
