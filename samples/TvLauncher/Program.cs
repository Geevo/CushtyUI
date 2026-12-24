// The launcher in a window on a PC, to work on it: arrows move, Enter opens, Escape goes back.
var window = new WindowOptions { Title = "Launcher", Width = 960, Height = 540, MinWidth = 960, MinHeight = 540 };
return DesktopHost.Run(new LauncherApp(new SampleApps()), window, new DesktopOptions { AddFonts = LauncherFonts.Add });
