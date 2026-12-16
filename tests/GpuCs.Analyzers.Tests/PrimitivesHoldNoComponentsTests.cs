using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GpuCs.Analyzers.Tests;

// GpuCs.Primitives is what a component is built out of: a whole app can be made on it with no component, and
// GpuCs.Components is built on its public calls as an app's own controls are. Some components' behaviour still lives
// in the primitives, known to them by a ControlPart or by a state type of its own. These lists are what is left to
// move: a name comes off as its component moves, and none is added. A component that needs something the primitives
// haven't got needs a general call there, one an app's own control could use.
public class PrimitivesHoldNoComponentsTests
{
    private const string Primitives = "src/GpuCs.Primitives";

    private static readonly string[] PartsLeft =
    [
        "Split", "Divider", "Tree", "TreeRow", "TreeChevron", "Table", "TableBody", "Header", "ColumnEdge", "TableRow",
        "TableHeader", "NumberField", "PasswordBox", "FieldText", "StepUp", "StepDown", "Reveal", "DateField",
        "ColorField", "FieldPopup", "CalGrid", "CalDay", "CalPrev", "CalNext", "ColorPad", "Expander",
        "ExpanderHeader", "ExpanderBody", "Accordion", "Banner", "BannerClose", "Toasts", "Toast", "ToastAction",
        "ToastClose", "Combo", "ComboList", "ComboOption", "ChipField", "Chip", "ChipRemove", "RichText", "RichBlock",
        "RichLink", "Field", "ColumnTitles", "ActiveCell", "SearchBox",
    ];

    private static readonly string[] SelectPartsLeft = ["Button", "List", "Option"];

    private static readonly string[] MenuPartsLeft = ["Bar", "Title", "Menu", "Item", "Sub", "Heading"];

    private static readonly string[] StatesLeft =
    [
        "ChipState", "ColorState", "ComboState", "DateState", "NumberState", "PaletteState", "SelectState",
        "SliderState", "SplitState", "TableState", "ToastState", "TreeState",
    ];

    // The states of input any element can take, which a control of an app's own is written with, and of drag and drop.
    private static readonly string[] GeneralStates =
        ["DragState", "KeyState", "PointerState", "StepState", "TextState", "WheelState"];

    [Test]
    [Arguments("ControlPart")]
    [Arguments("SelectPart")]
    [Arguments("MenuPart")]
    public async Task NoComponentsPartIsAdded(string name)
    {
        string[] left = name switch
        {
            "SelectPart" => SelectPartsLeft,
            "MenuPart" => MenuPartsLeft,
            _ => PartsLeft,
        };
        var parts = Declared<EnumDeclarationSyntax>()
            .Where(declared => declared.Identifier.ValueText == name)
            .SelectMany(declared => declared.Members)
            .Select(member => member.Identifier.ValueText)
            .Where(part => part != "None")
            .ToList();

        await Assert.That(parts).IsEquivalentTo(left)
            .Because($"{name} names components' parts: one that moved comes off the list here, and none is added");
    }

    [Test]
    public async Task NoComponentsStateIsAdded()
    {
        var states = Declared<ClassDeclarationSyntax>()
            .Where(declared => declared.Parent is BaseNamespaceDeclarationSyntax)
            .Where(declared => declared.Modifiers.Any(modifier => modifier.ValueText == "public"))
            .Select(declared => declared.Identifier.ValueText)
            .Where(state => state.EndsWith("State", StringComparison.Ordinal))
            .Distinct()
            .ToList();

        await Assert.That(states).IsEquivalentTo(StatesLeft.Concat(GeneralStates))
            .Because("a component's state belongs in GpuCs.Components, and one that moved comes off the list here");
    }

    private static IEnumerable<T> Declared<T>()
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

        string directory = Path.Combine(root, Primitives);
        return Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Replace('\\', '/').Contains("/obj/"))
            .SelectMany(file => CSharpSyntaxTree.ParseText(File.ReadAllText(file)).GetRoot().DescendantNodes())
            .OfType<T>();
    }
}
