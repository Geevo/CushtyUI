using System.Diagnostics;

// Several windows open and drawing at once, for the GPU driver and the compositor: the first opens the others before
// it's on screen itself, every window draws each frame, and after a while the process exits with all of them open.
// STRESS_WINDOWS=<count> STRESS_SECONDS=<seconds>
public sealed partial class WindowsApp(int others, double seconds) : ComponentApp
{
    private const int Steps = 300;
    private static readonly long OpenedAt = Stopwatch.GetTimestamp();
    private int _frame;

    protected override void Render()
    {
        if (_frame++ == 0)
        {
            for (int i = 0; i < others; i++)
            {
                var options = new WindowOptions { Title = "Stress window", Width = 400, Height = 300 };
                OpenWindow(new WindowsApp(others: 0, double.PositiveInfinity), options);
            }
        }

        Box().Size(60 + (_frame % Steps), 60).Fill(Colors.Accent);
        if (Stopwatch.GetElapsedTime(OpenedAt).TotalSeconds > seconds)
        {
            Environment.Exit(0);
        }

        RenderNextFrame();
    }
}
