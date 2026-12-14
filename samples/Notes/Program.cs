// Fonts: the system's (Noto, DejaVu) unless given, as the Gallery gives Inter:
// Fonts = new UiFontFiles { Regular = "Fonts/Inter-Regular.ttf", Bold = "Fonts/Inter-SemiBold.ttf" }
// A variable font at two weights: { Regular = inter, Bold = inter, Weight = 440, BoldWeight = 530 }
var options = new DesktopOptions { Title = "Notes", Width = 900, Height = 600, MinWidth = 360, MinHeight = 400 };
return DesktopHost.Run(new NotesApp(), options);
