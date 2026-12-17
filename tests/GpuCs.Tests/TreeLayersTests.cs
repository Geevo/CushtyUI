using System.Text.RegularExpressions;

namespace GpuCs.Tests;

/// <summary>
/// The classes an ElementTree is made of, in levels: each may name only those of the levels below its own, never one
/// beside it, one above it or the tree, so what it needs can be read at its top and nothing goes round in a circle.
/// The tree alone knows them all.
/// </summary>
public partial class TreeLayersTests
{
    // A class taken out of the tree is put here, at the lowest level it can be.
    private static readonly string[][] Levels =
    [
        ["Nodes", "Sender", "MiddleScroll", "LayoutRules", "RowPlaces"],
        ["Marks", "Scrollers", "KeyboardFocus", "Pointer", "OnScreen", "Popups", "WheelScroll",
            "RovingGroups", "ChildRoom", "PinnedCells", "StickyElements"],
        ["Sections", "Fields", "PageSelection", "PopupBounds", "OpenMenus", "ScrollbarInput", "DragDrop",
            "DragScroll", "TabOrder", "ControlParts", "FocusAreas", "Grids", "WrappedLines", "ListPlace"],
        ["Documents", "FieldDrawing", "Controls", "ScrollExtents"],
        ["Matches", "Misspellings", "ElementLayout"],
    ];

    [GeneratedRegex(@"//.*$", RegexOptions.Multiline)]
    private static partial Regex Comments();

    [GeneratedRegex(@"(class \w+(<\w+>)?|public \w+)\([^)]*\bNodes \w+")]
    private static partial Regex TakesNodes();

    [Test]
    public async Task AClassOfTheTreeUsesOnlyThoseBelowIt()
    {
        string folder = Folder();
        var wrong = new List<string>();
        for (int level = 0; level < Levels.Length; level++)
        {
            foreach (string name in Levels[level])
            {
                string code = Code(Path.Combine(folder, name + ".cs"));
                IEnumerable<string> forbidden = Levels[level..].SelectMany(names => names).Append("ElementTree");
                foreach (string other in forbidden)
                {
                    // A member of the same name (node.Marks) is no use of the class.
                    if (other != name && Regex.IsMatch(code, $@"(?<![\w.]){other}\b"))
                    {
                        wrong.Add($"{name} uses {other}, which isn't below it");
                    }
                }
            }
        }

        await Assert.That(wrong).IsEmpty().Because(string.Join('\n', wrong));
    }

    [Test]
    public async Task EveryClassMadeOnTheElementsHasALevel()
    {
        var missing = new List<string>();
        foreach (string file in Directory.EnumerateFiles(Folder(), "*.cs"))
        {
            string name = Path.GetFileNameWithoutExtension(file);
            if (TakesNodes().IsMatch(Code(file)) && !Levels.Any(level => level.Contains(name)))
            {
                missing.Add(name);
            }
        }

        await Assert.That(missing).IsEmpty().Because(string.Join('\n', missing));
    }

    private static string Code(string file) => Comments().Replace(File.ReadAllText(file), "");

    private static string Folder()
    {
        string? root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "GpuCs.slnx")))
        {
            root = Path.GetDirectoryName(root);
        }

        if (root == null)
        {
            Skip.Test("not run from the repository");
        }

        return Path.Combine(root, "src", "GpuCs.Primitives", "UI");
    }
}
