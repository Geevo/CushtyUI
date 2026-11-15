// Mail: a sample. A message being written: recipients as chips with suggestions from the contacts, Cc and
// Bcc in an expander, a warning banner while someone outside example.org is on it, a rich-text body with a formatting
// toolbar and a right-click menu, and after Send a dialog with the message as HTML and as plain text, then a toast
// with Undo.
//
//   (no args)                                   interactive
//   --shot <file.png> [light] [2x] [suggest|sent|crowded|link|spelling]  a screenshot: suggestions open, after Send,
//                                                                many recipients, the link dialog, or typos with the
//                                                                subject's spelling menu open (needs en_US installed)
//
// Recipients: type part of a name or an address; Down and Up move through the suggestions and Enter takes one. A comma
// or Enter makes a chip of what was typed. Backspace in an empty field selects the last chip and again removes it.
// F6 reaches the toast after Send. In the body: Ctrl+B, I and U, Ctrl+K for a link, Tab and Shift+Tab in a list, Enter
// in an empty list item leaves the list, Shift+Enter breaks the line, Ctrl+Shift+V pastes plain text. The subject and
// body are spellchecked with the desktop's Hunspell dictionaries: right-click a word with a wavy line for suggestions,
// Add to dictionary (kept in ~/.config/gpu-cs/words) or Ignore; the Spelling menu beside Send turns it off or picks languages.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;
using Mail;

if (args.Length > 1 && args[0] == "--shot")
{
    string mode = Array.IndexOf(args, "suggest") > 1 ? "suggest" : Array.IndexOf(args, "sent") > 1 ? "sent"
        : Array.IndexOf(args, "crowded") > 1 ? "crowded" : Array.IndexOf(args, "link") > 1 ? "link"
        : Array.IndexOf(args, "spelling") > 1 ? "spelling" : "";
    return MailShot.Run(args[1], Array.IndexOf(args, "light") > 1, Array.IndexOf(args, "2x") > 1 ? 2 : 1, mode);
}

var checker = new SpellChecker
{
    LearnedWordsFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "gpu-cs", "words"),
};
_ = checker.LoadAsync(); // until it loads, every word counts as right
return DesktopHost.Run(new MailApp(checker), new DesktopOptions
{
    Title = "gpu-cs · Mail", Width = MailApp.Width, Height = MailApp.Height, AddFonts = MailFonts.Add,
});

