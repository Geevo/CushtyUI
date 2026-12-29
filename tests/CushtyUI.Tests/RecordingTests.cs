using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Hosting.Filming;
using CushtyUI.Motion;
using CushtyUI.Text;

namespace CushtyUI.Tests;

/// <summary>A field, a button and a box a click sends across the window: enough to film.</summary>
internal sealed partial class FilmedApp : App
{
    public static readonly ColorF Back = new(0.1f, 0.1f, 0.1f);
    public static readonly ColorF BoxColour = new(0, 0, 1);

    private readonly TextEditor _name = new("");

    public string Name => _name.Text.ToString();
    public int Sent { get; private set; }
    public double SentAt { get; private set; }

    [Command]
    private void Send()
    {
        Sent++;
        SentAt = Now;
    }

    protected override void Render()
    {
        Root.Fill(Back);
        TextField(_name, "Name").Width(160).Absolute(20, 20);
        Button("Send", SendCommand).Absolute(300, 20);
        float boxX = Sent % 2 == 0 ? 20 : 300;
        Box(label: "Target").Size(40, 40).Fill(BoxColour).Absolute(boxX, 200).Animate(new SpringSpec(4));
    }
}

/// <summary>A button some way down a page, which notes where it is scrolled to at every frame while watched.</summary>
internal sealed partial class LongPage : App
{
    public int Pressed { get; private set; }
    public bool Watched { get; set; }
    public List<float> Places { get; } = [];

    [Command]
    private void Press() => Pressed++;

    protected override void Render()
    {
        if (Watched)
        {
            Places.Add(ScrollOffsetOf("page").Y);
            RenderNextFrame();
        }

        using (Column(id: "page").FillWidth().Grow().ScrollY())
        {
            Box(label: "Top").FillWidth().Height(900).KeepSize();
            Button("Far", PressCommand);
            Box(label: "Rest").FillWidth().Height(400).KeepSize();
        }
    }
}

/// <summary>
/// A film of a headless window: a frame for every 1/60 s of its clock, with a pointer that takes its time, a camera on
/// the finished picture, and nothing changed for a window that isn't filmed.
/// </summary>
public class RecordingTests
{
    private static HeadlessHost Open(FontLibrary fonts, FilmedApp app, bool render = true)
    {
        var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts, Render = render });
        host.Settle();
        return host;
    }

    private static string NewFolder() =>
        Path.Combine(Path.GetTempPath(), $"cushtyui-recording-{Guid.NewGuid():N}");

    private static RgbaImage Frame(string folder, int number) =>
        Png.Load(Path.Combine(folder, $"frame-{number:00000}.png"));

    private static int Differing(RgbaImage first, RgbaImage second, int tolerance = 0)
    {
        int differing = 0;
        for (int i = 0; i < first.Pixels.Length; i += 4)
        {
            for (int channel = 0; channel < 3; channel++)
            {
                if (Math.Abs(first.Pixels[i + channel] - second.Pixels[i + channel]) > tolerance)
                {
                    differing++;
                    break;
                }
            }
        }

        return differing;
    }

    [Test]
    public async Task EveryStepOfTheClockIsAFrameAtTheWindowsSize()
    {
        SkipUndrawn.RequireDrawing();
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(fonts, new FilmedApp());
        RgbaImage before = host.Capture();
        string folder = NewFolder();
        try
        {
            using (Recording film = host.Record(folder, fps: 30))
            {
                host.Advance(0.5);
                await Assert.That(film.Frames).IsEqualTo(16); // both ends of the half second
                await Assert.That((film.Width, film.Height)).IsEqualTo((400, 300));
                Assert.Throws<InvalidOperationException>(() => host.Record(folder));
            }

            await Assert.That(Directory.GetFiles(folder).Length).IsEqualTo(16);
            // Drawn at twice the size and brought back to it, it is the same picture but for the smoothing of edges.
            await Assert.That(Differing(before, Frame(folder, 1), tolerance: 40)).IsLessThan(200);
            await Assert.That(host.Ui.Scale).IsEqualTo(1f);
            await Assert.That(Differing(before, host.Capture())).IsEqualTo(0);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    public async Task ThePointerTravelsPressesAndTypesInTimeOnlyWhileFilmed()
    {
        SkipUndrawn.RequireDrawing();
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FilmedApp();
        using HeadlessHost host = Open(fonts, app);
        host.Click("Send");
        await Assert.That(app.SentAt).IsEqualTo(host.Now); // not filmed, a click takes no time

        string folder = NewFolder();
        try
        {
            using (Recording film = host.Record(folder))
            {
                double start = host.Now;
                film.Move("Name", over: 0.5);
                await Assert.That(host.Now - start).IsEqualTo(0.5).Within(0.001);
                (float x, float y) = HeadlessHost.MiddleOf(host.Find("Name"));
                await Assert.That((host.Pointer.X, host.Pointer.Y)).IsEqualTo((x, y));

                film.Click("Name");
                start = host.Now;
                host.Advance(0.2); // the field's focus ring comes to rest
                RgbaImage still = Frame(folder, film.Frames);
                film.Type("abcd", over: 1);
                await Assert.That(app.Name).IsEqualTo("abcd");
                await Assert.That(host.Now - start).IsEqualTo(1.2).Within(0.001);

                // Letters come one by one: halfway through the second there is less written than at its end.
                RgbaImage halfway = Frame(folder, film.Frames - 28);
                RgbaImage whole = Frame(folder, film.Frames);
                await Assert.That(Differing(still, halfway, 40)).IsGreaterThan(0);
                await Assert.That(Differing(still, whole, 40)).IsGreaterThan(Differing(still, halfway, 40));

                start = host.Now;
                film.Click("Send");
                await Assert.That(app.Sent).IsEqualTo(2);
                await Assert.That(app.SentAt - start).IsGreaterThan(0.3); // the way there, and the press
            }

            await Assert.That(host.ButtonHeld).IsFalse();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // The box takes some seconds to cross: unfilmed, a click waits for it, which on film is a pause with nothing in it.
    [Test]
    public async Task MotionHoldsAFilmUpForHalfASecondAtMost()
    {
        SkipUndrawn.RequireDrawing();
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(fonts, new FilmedApp());
        host.Click("Send");
        await Assert.That(host.Settle()).IsGreaterThan(2);

        string folder = NewFolder();
        try
        {
            using (host.Record(folder))
            {
                host.Click("Send");
                await Assert.That(host.Settle()).IsEqualTo(0.5).Within(0.02);
            }

            await Assert.That(host.Settle()).IsGreaterThan(1.5); // and still moving afterwards
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    public async Task ThePageGlidesToWhatIsOutOfSightWhileFilmed()
    {
        SkipUndrawn.RequireDrawing();
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LongPage();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        string folder = NewFolder();
        try
        {
            using (Recording film = host.Record(folder))
            {
                app.Watched = true;
                app.Invalidate();
                double start = host.Now;
                film.Click("Far");
                await Assert.That(app.Pressed).IsEqualTo(1); // the page has come to rest under the pointer
                await Assert.That(host.Now - start).IsLessThan(2.5); // though the app never does
            }

            float way = app.Places[^1] - app.Places[0];
            float most = app.Places.Zip(app.Places.Skip(1), (before, after) => after - before).Max();
            await Assert.That(way).IsGreaterThan(600);
            await Assert.That(most / way).IsLessThan(0.08f); // of the way in one frame: at the app's own speed, 0.2
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    public async Task ThePointerIsInThePictureAndGoneFromWhereItWas()
    {
        SkipUndrawn.RequireDrawing();
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(fonts, new FilmedApp());
        string folder = NewFolder();
        try
        {
            using (Recording film = host.Record(folder))
            {
                host.Advance(0.1);
                int without = film.Frames;
                host.MoveTo(100, 120, over: 0.2);
                host.Advance(0.05);
                int with = film.Frames;
                host.MoveTo(300, 120, over: 0.2);
                host.Advance(0.05);

                RgbaImage empty = Frame(folder, without);
                await Assert.That(Brightest(Frame(folder, with), 100, 120)).IsGreaterThan(230); // its white edge
                await Assert.That(Brightest(empty, 100, 120)).IsLessThan(40);
                await Assert.That(Brightest(Frame(folder, film.Frames), 100, 120)).IsLessThan(40);
                await Assert.That(Brightest(Frame(folder, film.Frames), 300, 120)).IsGreaterThan(230);
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        static int Brightest(RgbaImage image, int x, int y)
        {
            int brightest = 0;
            for (int row = y; row < y + 20; row++)
            {
                for (int column = x; column < x + 14; column++)
                {
                    brightest = Math.Max(brightest, image.Pixel(column, row)[0]);
                }
            }

            return brightest;
        }
    }

    [Test]
    public async Task ZoomedToTwiceTheSizeAFrameIsTheWindowsOwnPixels()
    {
        SkipUndrawn.RequireDrawing();
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(fonts, new FilmedApp());
        string folder = NewFolder();
        try
        {
            using Recording film = host.Record(folder);
            film.Zoom("Send", 2, over: 0.3);
            host.Advance(0.05);
            RgbaImage frame = Frame(folder, film.Frames);
            RgbaImage window = host.Capture(); // at the scale it is filmed at, twice its own
            await Assert.That((window.Width, window.Height)).IsEqualTo((800, 600));

            // The button is near the top right, so the camera stops at that corner: the right half of the top half.
            int differing = 0;
            for (int y = 0; y < frame.Height; y++)
            {
                for (int x = 0; x < frame.Width; x++)
                {
                    differing += frame.Pixel(x, y).SequenceEqual(window.Pixel(x + 400, y)) ? 0 : 1;
                }
            }

            await Assert.That(differing).IsEqualTo(0);

            film.ZoomOut(over: 0.3);
            host.Advance(0.05);
            await Assert.That(Differing(Frame(folder, 1), Frame(folder, film.Frames), tolerance: 1)).IsEqualTo(0);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    [Arguments(1)]
    [Arguments(4)]
    [Arguments(37)]
    public async Task AWholeFrameMatchesTwoIdenticalBlurSamples(int width)
    {
        const int Height = 71;
        var picture = new RgbaImage(width * 2, Height * 2);
        new Random(31).NextBytes(picture.Pixels);
        var mixer = new FrameMixer(width, Height);
        var view = new RectF(0, 0, width, Height);
        byte[] direct = [.. mixer.Add(picture, view, 2, last: true)!.Pixels];
        await Assert.That(mixer.Add(picture, view, 2, last: false)).IsNull();
        RgbaImage blurred = mixer.Add(picture, view, 2, last: true)!;
        await Assert.That(direct.AsSpan().SequenceEqual(blurred.Pixels)).IsTrue();

        // A zoomed picture has different row weights and needs a scratch row for each worker.
        var zoom = new RectF(0.125f, 0.25f, width * 0.5f, Height * 0.5f);
        var zoomed = new FrameMixer(width, Height);
        byte[] single = [.. zoomed.Add(picture, zoom, 2, last: true)!.Pixels];
        zoomed.Add(picture, zoom, 2, last: false);
        RgbaImage pair = zoomed.Add(picture, zoom, 2, last: true)!;
        await Assert.That(single.AsSpan().SequenceEqual(pair.Pixels)).IsTrue();
    }

    [Test]
    public async Task BlurIsTheMeanOfTheMomentsInAFrame()
    {
        var mixer = new FrameMixer(2, 1);
        var whole = new RectF(0, 0, 2, 1);
        mixer.Add(Picture(0, 200), whole, scale: 1, last: false);
        RgbaImage frame = mixer.Add(Picture(100, 200), whole, scale: 1, last: true)!;
        await Assert.That((int)frame.Pixels[0]).IsEqualTo(50);
        await Assert.That((int)frame.Pixels[4]).IsEqualTo(200);

        // The next frame starts afresh.
        frame = mixer.Add(Picture(10, 20), whole, scale: 1, last: true)!;
        await Assert.That((int)frame.Pixels[0]).IsEqualTo(10);

        static RgbaImage Picture(byte left, byte right)
        {
            var image = new RgbaImage(2, 1);
            image.Pixels[0] = left;
            image.Pixels[4] = right;
            return image;
        }
    }

    [Test]
    public async Task AZoomWithNoNumberFitsWhatItNames()
    {
        var camera = new Camera(400, 300);
        await Assert.That(camera.TimesToFit(200, 20, most: 2)).IsEqualTo(1.6f); // four fifths of the width
        await Assert.That(camera.TimesToFit(20, 160, most: 2)).IsEqualTo(1.5f); // or of the height
        await Assert.That(camera.TimesToFit(40, 40, most: 2)).IsEqualTo(2f);
        await Assert.That(camera.TimesToFit(400, 40, most: 2)).IsEqualTo(1f);
        await Assert.That(camera.TimesToFit(0, 0, most: 2)).IsEqualTo(2f);

        SkipUndrawn.RequireDrawing();
        using FontLibrary fonts = Headless.BundledFonts();
        string told = NewFolder();
        string fitted = NewFolder();
        try
        {
            // The button is small, so as close as it gets is twice its size.
            foreach ((string folder, string zoom) in new[] { (told, "\"Send\" button 2"), (fitted, "\"Send\" button") })
            {
                using HeadlessHost host = Open(fonts, new FilmedApp());
                string script = $"record {folder} fps=20\nzoom {zoom} over=0.2\nadvance 0.1";
                var output = new StringWriter();
                int code = HeadlessScript.Execute(host, new StringReader(script), output, interactive: false);
                await Assert.That(code).IsEqualTo(0).Because(output.ToString());
            }

            int last = Directory.GetFiles(told).Length;
            await Assert.That(Directory.GetFiles(fitted).Length).IsEqualTo(last);
            await Assert.That(Differing(Frame(told, last), Frame(fitted, last))).IsEqualTo(0);
            await Assert.That(Differing(Frame(told, 1), Frame(told, last))).IsGreaterThan(100);
        }
        finally
        {
            Directory.Delete(told, recursive: true);
            Directory.Delete(fitted, recursive: true);
        }
    }

    [Test]
    public async Task WhatCannotBeRecordedSaysWhy()
    {
        SkipUndrawn.RequireDrawing();
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(fonts, new FilmedApp());
        string folder = NewFolder();
        await Assert.That(() => host.Record("film.gif")).Throws<ArgumentException>()
            .WithMessageContaining("an .mp4 file, or a folder");
        await Assert.That(() => new Mp4File(Path.GetFullPath("film.mp4"), 64, 64, 60, encoder: "no-such-encoder"))
            .Throws<InvalidOperationException>().WithMessageContaining("needs ffmpeg on the PATH");
        await Assert.That(() => host.Record("film.mp4", sound: "no-such.wav")).Throws<FileNotFoundException>()
            .WithMessageContaining("There is no sound file");
        await Assert.That(() => host.Record(folder, sound: Environment.ProcessPath)).Throws<ArgumentException>()
            .WithMessageContaining("A folder of pictures has no sound");
        await Assert.That(host.Ui.Scale).IsEqualTo(1f); // none left the window at the film's scale

        try
        {
            using (host.Record(folder))
            {
                host.Resize(500, 300);
                await Assert.That(() => host.Advance(0.1)).Throws<InvalidOperationException>()
                    .WithMessageContaining("changed size while recording");
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        using HeadlessHost undrawn = Open(fonts, new FilmedApp(), render: false);
        await Assert.That(() => undrawn.Record(folder)).Throws<InvalidOperationException>()
            .WithMessageContaining("Nothing is drawn here");
    }

    [Test]
    public async Task AScriptRecordsZoomsAndTakesItsTime()
    {
        SkipUndrawn.RequireDrawing();
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FilmedApp();
        using HeadlessHost host = Open(fonts, app);
        string folder = NewFolder();
        string script = $"""
            move "Send" over=0.2
            record {folder} fps=20
            click "Name"
            type "over=1" over=0.3
            zoom "Send" button 1.5 over=0.2
            zoom out over=0.2
            record stop
            """;
        try
        {
            var output = new StringWriter();
            int code = HeadlessScript.Execute(host, new StringReader(script), output, interactive: false);
            await Assert.That(output.ToString()).Contains("frames of 400x300, to ");
            await Assert.That(code).IsEqualTo(0);
            await Assert.That(app.Name).IsEqualTo("over=1");
            await Assert.That(Directory.GetFiles(folder).Length).IsGreaterThan(20);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        foreach ((string line, string message) in new[]
        {
            ("record stop", "nothing is being recorded"),
            ("zoom \"Send\" 2", "record demo.mp4 first"),
        })
        {
            using HeadlessHost next = Open(fonts, new FilmedApp());
            var output = new StringWriter();
            await Assert.That(HeadlessScript.Execute(next, new StringReader(line), output, interactive: false))
                .IsEqualTo(1);
            await Assert.That(output.ToString()).Contains(message);
        }
    }

    // A script that ends without record stop still has its film.
    [Test]
    public async Task AnMp4IsWholeWhenTheScriptEnds()
    {
        SkipUndrawn.RequireDrawing();
        string path = NewFolder() + ".mp4";
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(fonts, new FilmedApp());
        try
        {
            var output = new StringWriter();
            int code = HeadlessScript.Execute(
                host, new StringReader($"record {path} blur=2\nclick \"Send\""), output, interactive: false);
            if (output.ToString().Contains("needs ffmpeg", StringComparison.Ordinal))
            {
                Skip.Test("there is no ffmpeg here to write an .mp4 with");
            }

            await Assert.That(code).IsEqualTo(0);
            byte[] film = await File.ReadAllBytesAsync(path);
            await Assert.That(System.Text.Encoding.ASCII.GetString(film, 4, 4)).IsEqualTo("ftyp");
            await Assert.That(film.AsSpan().IndexOf("moov"u8)).IsGreaterThan(0); // its index, written last
        }
        finally
        {
            File.Delete(path);
        }
    }

    // A track shorter than the film is followed by silence, and the film is as long as its pictures.
    [Test]
    public async Task ASoundIsLaidUnderAnMp4()
    {
        SkipUndrawn.RequireDrawing();
        string path = NewFolder() + ".mp4";
        string sound = NewFolder() + ".wav";
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(fonts, new FilmedApp());
        try
        {
            await File.WriteAllBytesAsync(sound, Tone(seconds: 0.5));
            var output = new StringWriter();
            string script = $"record {path} fps=20 sound=\"{sound}\"\nadvance 1.5";
            int code = HeadlessScript.Execute(host, new StringReader(script), output, interactive: false);
            if (output.ToString().Contains("needs ffmpeg", StringComparison.Ordinal))
            {
                Skip.Test("there is no ffmpeg here to write an .mp4 with");
            }

            await Assert.That(code).IsEqualTo(0).Because(output.ToString());
            byte[] film = await File.ReadAllBytesAsync(path);
            await Assert.That(film.AsSpan().IndexOf("avc1"u8)).IsGreaterThan(0);
            await Assert.That(film.AsSpan().IndexOf("mp4a"u8)).IsGreaterThan(0);
            await Assert.That(LengthOf(film)).IsBetween(1.45, 1.6);
            await Assert.That(File.Exists(path + ".sound.mp4")).IsFalse();

            // What isn't sound costs the track, not the film.
            await File.WriteAllTextAsync(sound, "not a sound");
            using HeadlessHost next = Open(fonts, new FilmedApp());
            await Assert.That(() =>
            {
                using Recording again = next.Record(path, fps: 20, sound: sound);
                again.Wait(0.2);
            }).Throws<InvalidOperationException>().WithMessageContaining("without it");
            await Assert.That(new FileInfo(path).Length).IsGreaterThan(0);
        }
        finally
        {
            File.Delete(path);
            File.Delete(sound);
        }
    }

    // The film's length in seconds, from its header (mvhd): a time scale and a duration, each 32 bits.
    private static double LengthOf(byte[] film)
    {
        ReadOnlySpan<byte> header = film.AsSpan(film.AsSpan().IndexOf("mvhd"u8) + 16);
        double ticksPerSecond = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header);
        return System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header[4..]) / ticksPerSecond;
    }

    // A WAV of one note: 8,000 samples a second, 16 bits, one channel.
    private static byte[] Tone(double seconds)
    {
        const int Rate = 8000;
        const double Note = 440;
        int samples = (int)(Rate * seconds);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36 + (samples * 2));
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(Rate);
        writer.Write(Rate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(samples * 2);
        for (int i = 0; i < samples; i++)
        {
            writer.Write((short)(8000 * Math.Sin(2 * Math.PI * Note * i / Rate)));
        }

        writer.Flush();
        return stream.ToArray();
    }
}
