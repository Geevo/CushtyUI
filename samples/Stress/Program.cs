int rows = int.TryParse(Environment.GetEnvironmentVariable("STRESS_ROWS"), out int given) ? given : 5000;
return DesktopHost.Run(new StressApp(rows), new DesktopOptions { Title = "Stress", Width = 1000, Height = 700 });
