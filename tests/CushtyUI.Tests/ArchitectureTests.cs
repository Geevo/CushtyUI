using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace CushtyUI.Tests;

// Which library may use which, read from the projects themselves: what each references, which may see its internals,
// and what it takes from NuGet. A change to any of them fails here until it's added below, on purpose, with its
// reason, so a boundary doesn't wear away one convenient reference at a time.
public partial class ArchitectureTests
{
    // Each library and the ones it builds on. Unicode, the decoders and D-Bus depend on nothing; the fonts
    // on Unicode and the decoders; Core on the decoders alone; Platform knows the system and the GPU, never the UI;
    // CushtyUI, the UI's primitives, knows Core and nothing of a window; Components is built on its
    // public calls, as an app's own controls are; Hosting is what joins the UI to a platform; Web hosts the same UI in
    // a browser without the desktop's Platform.
    private static readonly Dictionary<string, string[]> References = new()
    {
        ["CushtyUI.Imaging.Codecs"] = [],
        ["CushtyUI.Text.Unicode"] = [],
        ["CushtyUI.DesktopBus"] = [],
        ["CushtyUI.Analyzers"] = [],
        ["CushtyUI.Text.Fonts"] = ["CushtyUI.Imaging.Codecs", "CushtyUI.Text.Unicode"],
        ["CushtyUI.Core"] = ["CushtyUI.Imaging.Codecs"],
        ["CushtyUI.Platform"] =
            ["CushtyUI.Core", "CushtyUI.DesktopBus", "CushtyUI.Text.Fonts", "CushtyUI.Text.Unicode"],
        ["CushtyUI"] = ["CushtyUI.Core"],
        ["CushtyUI.Components"] = ["CushtyUI"],
        ["CushtyUI.Hosting"] = ["CushtyUI", "CushtyUI.DesktopBus", "CushtyUI.Platform"],
        ["CushtyUI.Web"] = ["CushtyUI"],
        ["CushtyUI.Web.BrowserWasm"] = ["CushtyUI.Web"],
        ["CushtyUI.Web.NetWasm"] = ["CushtyUI", "CushtyUI.Web"],
    };

    // Who may see a library's internals besides its tests. Core's scene, compositor and text internals are drawn by
    // the renderers (Platform), built on by the UI (CushtyUI) and run by the hosts (Hosting, Web); the UI's tree
    // and context are driven by the hosts. Platform's windows are made by Hosting. Core uses the codecs' validated
    // DDS level to keep just its compressed blocks for renderers that can upload them directly.
    private static readonly Dictionary<string, string[]> Friends = new()
    {
        ["CushtyUI.Imaging.Codecs"] = ["CushtyUI.Core"],
        ["CushtyUI.Core"] = ["CushtyUI", "CushtyUI.Hosting", "CushtyUI.Platform", "CushtyUI.Web"],
        ["CushtyUI"] = ["CushtyUI.Hosting", "CushtyUI.Web"],
        ["CushtyUI.Platform"] = ["CushtyUI.Hosting"],
    };

    // NuGet packages: Roslyn, in the analyzers alone, which run in the compiler and ship in no app.
    private static readonly Dictionary<string, string[]> Packages = new()
    {
        ["CushtyUI.Analyzers"] = ["Microsoft.CodeAnalysis.CSharp"],
    };

    private const string Analyzers = "CushtyUI.Analyzers";

    [Test]
    public async Task EachLibraryReferencesOnlyWhatItBuildsOn()
    {
        List<string> wrong = [];
        foreach (Project project in Projects())
        {
            string[] allowed = References.GetValueOrDefault(project.Name, ["(a library not listed here)"]);
            Compare(wrong, project.Name, "references", project.References, allowed);
        }

        await Assert.That(string.Join("\n", wrong)).IsEqualTo("").Because(Fix);
    }

    [Test]
    public async Task OnlyTheListedLibrariesSeeAnothersInternals()
    {
        List<string> wrong = [];
        foreach (Project project in Projects())
        {
            string[] allowed = Friends.GetValueOrDefault(project.Name, []);
            Compare(wrong, project.Name, "lets see its internals", [.. project.Friends.Where(IsNotTests)], allowed);
        }

        await Assert.That(string.Join("\n", wrong)).IsEqualTo("").Because(Fix);
    }

    // The analyzers run in the compiler: a library takes them as an analyzer, never as an assembly it ships with,
    // and only they take Roslyn or any other package.
    [Test]
    public async Task NoLibraryShipsTheAnalyzersOrAPackage()
    {
        List<string> wrong = [];
        foreach (Project project in Projects())
        {
            if (project.ShipsAnalyzers)
            {
                wrong.Add($"{project.Name} references {Analyzers} as an assembly: OutputItemType=\"Analyzer\" "
                    + "ReferenceOutputAssembly=\"false\" makes it the compiler's alone");
            }

            string[] allowed = Packages.GetValueOrDefault(project.Name, []);
            Compare(wrong, project.Name, "takes the package", project.Packages, allowed);
        }

        await Assert.That(string.Join("\n", wrong)).IsEqualTo("").Because(Fix);
    }

    // The rules hold the projects as they are: every library is listed, and each listed is one.
    [Test]
    public async Task EveryLibraryIsListed()
    {
        string[] found = [.. Projects().Select(project => project.Name).Order()];
        string[] listed = [.. References.Keys.Order()];
        await Assert.That(string.Join(", ", found)).IsEqualTo(string.Join(", ", listed)).Because(Fix);
    }

    private const string Fix = "a change to which library builds on which goes in ArchitectureTests' lists, with "
        + "its reason, or the reference comes out";

    private static bool IsNotTests(string friend) => friend != "CushtyUI.Tests";

    private static void Compare(List<string> wrong, string project, string verb, string[] found, string[] allowed)
    {
        foreach (string extra in found.Except(allowed).Order())
        {
            wrong.Add($"{project} {verb} {extra}, which the rules don't allow");
        }

        foreach (string gone in allowed.Except(found).Order())
        {
            wrong.Add($"{project} no longer {verb} {gone}: take it out of the rules too");
        }
    }

    private sealed record Project(string Name, string[] References, string[] Friends, string[] Packages,
        bool ShipsAnalyzers);

    // Each library under src, as its project file and its own source say.
    private static List<Project> Projects()
    {
        string root = Repository.RootOrSkip();
        List<Project> projects = [];
        foreach (string file in Directory.GetFiles(Path.Combine(root, "src"), "*.csproj", SearchOption.AllDirectories))
        {
            XElement[] items = [.. XDocument.Load(file).Descendants()];
            XElement[] references = [.. items.Where(item => item.Name.LocalName == "ProjectReference")];
            string[] assemblies = [.. references.Where(reference => !IsAnalyzer(reference)).Select(NameOf).Order()];
            string[] friends =
            [
                .. items.Where(item => item.Name.LocalName == "InternalsVisibleTo").Select(Include),
                .. FriendsInSource(Path.GetDirectoryName(file)!),
            ];
            string[] packages = [.. items.Where(item => item.Name.LocalName == "PackageReference").Select(Include)];
            bool shipsAnalyzers = assemblies.Contains(Analyzers);
            string name = Path.GetFileNameWithoutExtension(file);
            projects.Add(new Project(name, [.. assemblies.Where(assembly => assembly != Analyzers)], friends,
                packages, shipsAnalyzers));
        }

        return projects;
    }

    private static string Include(XElement item) => item.Attribute("Include")?.Value ?? "";

    private static string NameOf(XElement reference) =>
        Path.GetFileNameWithoutExtension(Include(reference).Replace('\\', '/'));

    private static bool IsAnalyzer(XElement reference) =>
        reference.Attribute("OutputItemType")?.Value == "Analyzer"
        && reference.Attribute("ReferenceOutputAssembly")?.Value == "false";

    // [assembly: InternalsVisibleTo("...")] written in a library's own source, outside its build output.
    private static IEnumerable<string> FriendsInSource(string folder)
    {
        string bin = Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar;
        string obj = Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar;
        foreach (string file in Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains(bin, StringComparison.Ordinal) || file.Contains(obj, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (Match friend in FriendAttribute().Matches(File.ReadAllText(file)))
            {
                yield return friend.Groups[1].Value;
            }
        }
    }

    [GeneratedRegex("""InternalsVisibleTo\(\s*"([^"]+)"\s*\)""")]
    private static partial Regex FriendAttribute();
}
