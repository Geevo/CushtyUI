using System.Text;

namespace CushtyUI.Hosting;

// What help prints: the commands on one screen, or the lines of Help about the ones named.
public static partial class HeadlessScript
{
    internal const string ShortHelp = """
        Quote a name; a role narrows it ("Save" button), #2 picks the second. help click says all that click takes.
          look    check   sweep   shot page.png ["name"]   tree ["name"] [depth=2]   find "name"   actions "name"
                  dump   diff a.png [b.png]   film sheet.png 0.3 ["name"]   windows
          use     click "name"   typeinto "field" "text"   type "text"   key enter   scroll "name" 300   menu "name"
                  focus "name"   hover "name"   drag "from" "to"   move "name"   release   middleclick "name"
          assert  expect "name" present|gone|focused|selected|checked|disabled|value=TEXT
          time    wait 1   wait "name"   advance 0.5   settle
          window  size 420 600   theme light|dark   scale 2   textscale 1.5   lang fr   motion reduced   window "title"
                  close   remote on
          system  clipboard   dialog file.txt   dropfile "name" a.txt   droptext   dragfile   leavedrag   dragout   urls
          measure alloc <command>   gpu   stats   names
          video   record demo.mp4   record stop   zoom "name"   zoom out
          session restart   save test.txt   quit   help all
        """;

    private static void WriteHelp(List<string> words, TextWriter output)
    {
        if (words.Count == 1)
        {
            output.WriteLine(ShortHelp);
            return;
        }

        if (words[1] == "all")
        {
            output.WriteLine(Help.TrimEnd()); // the ok after it on a line of its own
            return;
        }

        foreach (string command in words.GetRange(1, words.Count - 1))
        {
            string about = HelpOn(command);
            if (about.Length == 0)
            {
                throw new ArgumentException($"no command is called {command}: help lists them");
            }

            output.Write(about);
        }
    }

    // A command's lines start two spaces in, each followed by what it does, further in.
    internal static string HelpOn(string command)
    {
        var text = new StringBuilder();
        bool about = false;
        foreach (string line in Help.Split('\n'))
        {
            bool starts = line.Length > 2 && line[..2] == "  " && line[2] != ' ';
            if (starts)
            {
                about = NamesOf(line).Contains(command, StringComparer.OrdinalIgnoreCase);
            }
            else if (!line.StartsWith("  ", StringComparison.Ordinal))
            {
                about = false;
            }

            if (about)
            {
                text.Append(line.TrimEnd('\r')).Append('\n');
            }
        }

        return text.ToString();
    }

    // "click", or "capture" and "shot" where a line gives two names for one command.
    internal static IEnumerable<string> NamesOf(string line)
    {
        string[] words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        yield return words[0];
        if (words.Length > 2 && words[1] == "|" && words[2] != words[0])
        {
            yield return words[2];
        }
    }
}
