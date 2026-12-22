int rows = int.TryParse(Environment.GetEnvironmentVariable("STRESS_ROWS"), out int given) ? given : 5000;
if (int.TryParse(Environment.GetEnvironmentVariable("STRESS_WINDOWS"), out int windows))
{
    double seconds = double.TryParse(Environment.GetEnvironmentVariable("STRESS_SECONDS"), out double set) ? set : 3;
    return DesktopHost.Run(
        new WindowsApp(windows - 1, seconds),
        new WindowOptions { Title = "Stress windows", Width = 700, Height = 500 });
}

if (int.TryParse(Environment.GetEnvironmentVariable("STRESS_RENDERS"), out int counted))
{
    return DesktopHost.Run(
        new RendersApp(counted),
        new WindowOptions { Title = "Stress renders", Width = 400, Height = 300 });
}

if (Environment.GetEnvironmentVariable("STRESS_WEB") == "1")
{
    return DesktopHost.Run(new WebApp(), new WindowOptions { Title = "Stress web", Width = 400, Height = 300 });
}

return DesktopHost.Run(new StressApp(rows), new WindowOptions { Title = "Stress", Width = 1000, Height = 700 });
