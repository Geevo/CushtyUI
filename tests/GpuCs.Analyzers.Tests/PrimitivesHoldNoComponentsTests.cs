using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GpuCs.Analyzers.Tests;

// GpuCs.Primitives is what a component is built out of: a whole app can be made on it with no component, and
// GpuCs.Components is built on its public calls as an app's own controls are. The element tree knew the
// components' parts by name once and held their states: none is to come back. A component that needs something the
// primitives haven't got needs a general call there, one an app's own control could use.
public class PrimitivesHoldNoComponentsTests
{
    private const string Primitives = "src/GpuCs.Primitives";

    // The states of input any element can take, which a control of an app's own is written with, and of drag and drop.
    private static readonly string[] GeneralStates =
    [
        "ControlState", "DocumentState", "DragState", "KeyState", "LayoutState", "PointerState", "StepState",
        "TextState", "WheelState", "RowsState",
    ];

    [Test]
    public async Task ThePrimitivesNameNoComponentsParts()
    {
        var parts = Declared<EnumDeclarationSyntax>()
            .Select(declared => declared.Identifier.ValueText)
            .Where(name => name.EndsWith("Part", StringComparison.Ordinal))
            .ToList();

        // What an element is to a text of several paragraphs, whoever's it is.
        await Assert.That(parts).IsEquivalentTo(["DocumentPart"])
            .Because("a component numbers its own parts, with ClickPart()");
    }

    [Test]
    public async Task ThePrimitivesHoldNoComponentsState()
    {
        var states = Declared<ClassDeclarationSyntax>()
            .Where(declared => declared.Parent is BaseNamespaceDeclarationSyntax)
            .Where(declared => declared.Modifiers.Any(modifier => modifier.ValueText == "public"))
            .Select(declared => declared.Identifier.ValueText)
            .Where(state => state.EndsWith("State", StringComparison.Ordinal))
            .Distinct()
            .ToList();

        await Assert.That(states).IsEquivalentTo(GeneralStates)
            .Because("a component's state belongs in GpuCs.Components");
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
