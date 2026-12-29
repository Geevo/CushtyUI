using CushtyUI.Diagnostics;
using CushtyUI.Hosting.Filming;
using CushtyUI.Platform;

namespace CushtyUI.Hosting;

/// <summary>
/// A film of a headless window, from <see cref="HeadlessHost.Record"/> until it is disposed. Every frame the host's
/// clock passes goes into it, whatever moves the clock: these calls, the host's own or a script's. The pointer is drawn
/// in, travels to what it clicks and presses it, and text is typed a letter at a time.
/// </summary>
/// <example><code>
/// using (Recording film = host.Record("demo.mp4", blur: 4))
/// {
///     film.Move("New message", over: 0.5);
///     film.Click("New message");
///     film.Type("Shipped it", over: 1.2);
///     film.Zoom("Message", over: 0.8);
/// }
/// </code></example>
public sealed class Recording : IDisposable
{
    // The window is drawn at this many times its scale, so what the camera goes up to twice as close to stays sharp.
    private const int Detail = 2;
    private const int MostFramesPerSecond = 240;
    private const int MostBlur = 64;

    /// <summary>How long the camera takes where it isn't told.</summary>
    internal const double ZoomSeconds = 0.8;

    private readonly HeadlessHost _host;
    private readonly FrameWriter _writer;
    private readonly FrameMixer _mixer;
    private readonly Camera _camera;
    private readonly DrawnPointer _pointer;
    private readonly RgbaImage _window; // as last drawn, without the pointer
    private readonly float _scaleBefore;
    private readonly double _start;
    private readonly int _fps, _blur;
    private int _drawn = -1; // the host's frame count when _window was read
    private long _samples;
    private bool _finished;

    internal Recording(HeadlessHost host, string path, int fps, int blur, string? sound)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(fps, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(fps, MostFramesPerSecond);
        ArgumentOutOfRangeException.ThrowIfLessThan(blur, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(blur, MostBlur);
        (_host, _fps, _blur, _scaleBefore) = (host, fps, blur, host.Ui.Scale);
        Path = path;
        Width = (int)MathF.Round(host.Ui.Width * _scaleBefore);
        Height = (int)MathF.Round(host.Ui.Height * _scaleBefore);
        _writer = FrameWriter.For(path, Width, Height, fps, sound);
        _mixer = new FrameMixer(Width, Height);
        _camera = new Camera(host.Ui.Width, host.Ui.Height);
        host.SetScale(_scaleBefore * Detail);
        (int drawnWidth, int drawnHeight) = host.DrawnSize;
        _window = new RgbaImage(drawnWidth, drawnHeight);
        _pointer = new DrawnPointer(_host.Ui.Scale);
        _start = host.Now;
    }

    /// <summary>The file, or the folder of pictures, the film goes to.</summary>
    public string Path { get; }

    /// <summary>The film's width in pixels: the window's, at its scale when recording began.</summary>
    public int Width { get; }

    /// <summary>The film's height in pixels.</summary>
    public int Height { get; }

    /// <summary>Frames in the film so far.</summary>
    public int Frames { get; private set; }

    /// <summary>How long the film is so far, in seconds.</summary>
    public double Seconds => (double)Frames / _fps;

    /// <summary>The app's time between two pictures: a frame's, or a part of it with blur.</summary>
    internal double Step => 1.0 / (_fps * _blur);

    private double NextSample => _start + (_samples * Step);

    /// <summary>
    /// Moves the pointer to the middle of the element with this name, scrolled into view first, in
    /// <paramref name="over"/> seconds, or as long as a person would take.
    /// </summary>
    public void Move(string name, Role role = Role.None, double? over = null)
    {
        (float x, float y) = HeadlessHost.MiddleOf(Host.Reach(name, role));
        Host.Hand.MoveTo(x, y, over);
    }

    /// <summary>
    /// Clicks the element with this name: the pointer goes there if it isn't there yet, and the button is held as long
    /// as a click takes.
    /// </summary>
    public void Click(string name, Role role = Role.None) => Host.Click(name, role);

    /// <summary>
    /// Types into the focused element a letter at a time, in <paramref name="over"/> seconds, or at a person's speed.
    /// </summary>
    public void Type(string text, double? over = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        Host.Hand.Type(text, over);
    }

    /// <summary>
    /// Brings the camera up to the element with this name in <paramref name="over"/> seconds: as close as shows all of
    /// it, twice its size at most, or until it is <paramref name="times"/> its size. The app isn't told: it is the
    /// finished picture that is enlarged, sharp to twice its size.
    /// </summary>
    public void Zoom(string name, float? times = null, Role role = Role.None, double over = ZoomSeconds)
    {
        if (times is { } given)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(given, 1, nameof(times));
        }

        SemanticNode element = Host.Reach(name, role);
        (float x, float y) = HeadlessHost.MiddleOf(element);
        float closer = times ?? _camera.TimesToFit(element.Bounds.Width, element.Bounds.Height, most: Detail);
        _camera.GoTo(x, y, closer, _host.Now, over);
        Host.Advance(over);
    }

    /// <summary>Takes the camera back to the whole window, in <paramref name="over"/> seconds.</summary>
    public void ZoomOut(double over = ZoomSeconds)
    {
        _camera.GoBack(_host.Now, over);
        Host.Advance(over);
    }

    /// <summary>Lets the film run on for these seconds, the app's clock with it.</summary>
    public void Wait(double seconds) => Host.Advance(seconds);

    /// <summary>Ends the film and waits until its file is written.</summary>
    public void Dispose()
    {
        if (_finished)
        {
            return;
        }

        _finished = true;
        _host.EndRecording();
        if (_host.CanBeFilmed)
        {
            _host.SetScale(_scaleBefore);
        }

        _writer.Finish();
    }

    // The window a user would be looking at: a dialog opened in a window of its own takes the clicks, though the film
    // is of the window it began with.
    private HeadlessHost Host
    {
        get
        {
            ObjectDisposedException.ThrowIf(_finished, this);
            return _host.Active;
        }
    }

    /// <summary>Takes the clock to a time by way of every picture due before it.</summary>
    internal void StepTo(double time)
    {
        const double Rounding = 1e-9;
        while (NextSample <= time + Rounding && _host.CanBeFilmed)
        {
            _host.SetTime(Math.Max(_host.Now, NextSample));
            TakePicture();
        }

        if (time > _host.Now)
        {
            _host.SetTime(time);
        }
    }

    private void TakePicture()
    {
        if (_host.DrawnSize != (_window.Width, _window.Height))
        {
            throw new InvalidOperationException(
                $"The window changed size while recording {Path}: give it its size before the recording starts.");
        }

        if (_host.FramesRendered != _drawn)
        {
            _host.CaptureInto(_window);
            _drawn = _host.FramesRendered;
        }

        _pointer.Follow(_host, Step);
        _pointer.DrawOn(_window);
        bool last = (_samples + 1) % _blur == 0;
        RgbaImage? frame = _mixer.Add(_window, _camera.ViewAt(_host.Now), _host.Ui.Scale, last);
        _pointer.TakeOff(_window);
        _samples++;
        if (frame != null)
        {
            _writer.Write(frame);
            Frames++;
        }
    }
}
