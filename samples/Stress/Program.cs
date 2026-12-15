int rows = int.TryParse(Environment.GetEnvironmentVariable("STRESS_ROWS"), out int given) ? given : 5000;
if (int.TryParse(Environment.GetEnvironmentVariable("STRESS_WINDOWS"), out int windows))
{
    double seconds = double.TryParse(Environment.GetEnvironmentVariable("STRESS_SECONDS"), out double set) ? set : 3;
    return DesktopHost.Run(
        new WindowsApp(windows - 1, seconds),
        new DesktopOptions { Title = "Stress windows", Width = 700, Height = 500 });
}

return DesktopHost.Run(new StressApp(rows), new DesktopOptions { Title = "Stress", Width = 1000, Height = 700 });
