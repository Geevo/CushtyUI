// A page that renders every frame and prints how many renders each second had: about the screen's rate while it's shown,
// one or two while it's minimised (eng/wayland-resize.sh, ACTION=minimise).
public sealed partial class RendersApp(int seconds) : App
{
    private int _renders;
    private int _second;
    private double _nextSecond = -1;

    [Command]
    private void EndSecond()
    {
        _second++;
        Console.WriteLine($"second {_second}: {_renders} renders");
        _renders = 0;
        _nextSecond = Now + 1;
        if (_second == seconds)
        {
            Context.Quit();
        }
    }

    protected override void Render()
    {
        if (_nextSecond < 0)
        {
            _nextSecond = Now + 1;
        }

        _renders++;
        At(_nextSecond, EndSecondCommand);
        Text($"{_renders}");
        RenderNextFrame();
    }
}
