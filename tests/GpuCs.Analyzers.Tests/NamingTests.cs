using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GpuCs.Analyzers.Tests;

// Names that say what they hold, in the parts of the repository rewritten to AGENTS.md's style. The user, reading the
// Gallery after its first rewrite: "still many pieces that don't make sense, single letter variables, I'm ok with
// short name variables, but they need to be more meaningful". So no name of one letter but a for loop's counter (i,
// j) and a coordinate (x, y), and no two-letter prefix standing for a page (IbStar, _edZoom, Act.SkRange), which
// the Gallery had 646 of, its pages sharing one class.
public class NamingTests
{
    private static readonly string[] Rewritten = ["samples/Gallery"];

    private static readonly HashSet<string> Coordinates = ["x", "y"];
    private static readonly HashSet<string> Counters = ["i", "j"];

    // Two-letter words a name may start with: OnClick, IsWide, ToggleAll, UpdateMenu are words, not prefixes.
    private static readonly HashSet<string> Words =
        ["on", "in", "is", "no", "my", "up", "to", "by", "as", "at", "of", "or", "go", "do", "if", "it", "be", "we", "ok"];

    [Test]
    public async Task RewrittenCodeHasNoSingleLetterNames()
    {
        var found = new List<string>();
        foreach ((string where, SyntaxToken name, SyntaxNode declaration) in Declarations())
        {
            string text = name.ValueText;
            if (text.Length != 1 || Coordinates.Contains(text))
                continue;
            bool counter = Counters.Contains(text) && declaration.Parent?.Parent is ForStatementSyntax;
            if (!counter)
                found.Add($"{where} '{text}'");
        }

        await Assert.That(found).IsEmpty().Because(string.Join('\n', found.Take(40)));
    }

    [Test]
    public async Task RewrittenCodeHasNoTwoLetterPrefixes()
    {
        var found = new List<string>();
        foreach ((string where, SyntaxToken name, _) in Declarations())
        {
            string text = name.ValueText.TrimStart('_');
            bool prefixed = text.Length > 2 && char.IsLetter(text[0]) && char.IsLower(text[1]) && char.IsUpper(text[2]);
            if (prefixed && !Words.Contains(text[..2].ToLowerInvariant()))
                found.Add($"{where} '{name.ValueText}'");
        }

        await Assert.That(found).IsEmpty().Because(string.Join('\n', found.Take(40)));
    }

    [Test]
    public async Task TheChecksFindWhatTheyAreFor()
    {
        const string Page = """
            class Page
            {
                private int _ibCount;
                void Draw(int s)
                {
                    for (int i = 0; i < 3; i++) { }
                    foreach (int k in new[] { 1 }) { }
                    float x = 0, y = 0;
                }
                void OnClick() { }
            }
            """;
        var names = Names(CSharpSyntaxTree.ParseText(Page).GetRoot()).Select(d => d.Name.ValueText).ToList();
        await Assert.That(names).Contains("_ibCount");
        await Assert.That(names).Contains("s");
        await Assert.That(names).Contains("k");
        await Assert.That(names).Contains("OnClick");
    }

    private static IEnumerable<(string Where, SyntaxToken Name, SyntaxNode Declaration)> Declarations()
    {
        string? root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "GpuCs.slnx")))
            root = Path.GetDirectoryName(root);
        if (root == null)
            yield break;

        foreach (string folder in Rewritten)
        {
            foreach (string file in Directory.EnumerateFiles(Path.Combine(root, folder), "*.cs", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (relative.Contains("/obj/") || relative.Contains("/bin/"))
                    continue;
                SyntaxNode tree = CSharpSyntaxTree.ParseText(File.ReadAllText(file)).GetRoot();
                foreach ((SyntaxToken name, SyntaxNode declaration) in Names(tree))
                {
                    int line = name.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                    yield return ($"{relative}:{line}", name, declaration);
                }
            }
        }
    }

    // Every name the code declares: fields, locals, parameters, loop and pattern variables, methods, properties,
    // types and enum members.
    private static IEnumerable<(SyntaxToken Name, SyntaxNode Declaration)> Names(SyntaxNode root)
    {
        foreach (SyntaxNode node in root.DescendantNodes())
        {
            SyntaxToken name = node switch
            {
                VariableDeclaratorSyntax variable => variable.Identifier,
                ParameterSyntax parameter => parameter.Identifier,
                ForEachStatementSyntax loop => loop.Identifier,
                SingleVariableDesignationSyntax designation => designation.Identifier,
                CatchDeclarationSyntax caught => caught.Identifier,
                LocalFunctionStatementSyntax function => function.Identifier,
                MethodDeclarationSyntax method => method.Identifier,
                PropertyDeclarationSyntax property => property.Identifier,
                EnumMemberDeclarationSyntax member => member.Identifier,
                BaseTypeDeclarationSyntax type => type.Identifier,
                _ => default,
            };
            if (name.ValueText.Length > 0)
                yield return (name, node);
        }
    }
}
