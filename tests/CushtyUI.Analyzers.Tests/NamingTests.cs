using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CushtyUI.Analyzers.Tests;

// Names that say what they hold, in the parts of the repository rewritten to AGENTS.md's style: short is fine, a
// letter isn't. So no name of one letter but a for loop's counter (i, j) and a coordinate (x, y), and no two-letter
// prefix standing for a page (IbStar, _edZoom, Act.SkRange), which the Gallery had 646 of, its pages sharing one
// class.
public class NamingTests
{
    private static readonly string[] Rewritten = ["samples/Gallery", "samples/TvLauncher", "src", "tests"];

    private static readonly HashSet<string> Coordinates = ["x", "y"];
    private static readonly HashSet<string> Counters = ["i", "j"];

    // A vector's and a colour's parts, named as System.Numerics and every graphics API name them, as members.
    private static readonly HashSet<string> Components = ["X", "Y", "Z", "W", "R", "G", "B", "A"];

    // Two-letter words a name may start with: OnClick, IsWide, AnOpenDialog, UpdateMenu are words, not prefixes. So are
    // the names of things that are two letters: UiApp, IdOf, QtLighter (the Qt toolkit's lighter()), Wayland's
    // wl_ types as WlMessage, and the window manager's names, X11's WM_ atoms and xdg_wm_base, as WmName.
    private static readonly HashSet<string> Words =
    [
        "on", "in", "is", "no", "my", "up", "to", "by", "as", "at", "of", "or", "go", "do", "if", "it", "be", "we",
        "ok", "an",
        "ui", "id", "tv", "qt", "wl", "wm",
    ];

    [Test]
    public async Task RewrittenCodeHasNoSingleLetterNames()
    {
        var found = new List<string>();
        foreach ((string where, SyntaxToken name, SyntaxNode declaration) in Declarations())
        {
            string text = name.ValueText;
            if (text.Length != 1 || Coordinates.Contains(text) || text == "_")
            {
                continue;
            }

            bool counter = Counters.Contains(text) && declaration.Parent?.Parent is ForStatementSyntax;
            bool member = declaration is PropertyDeclarationSyntax
                || (declaration is ParameterSyntax && declaration.Parent?.Parent is RecordDeclarationSyntax)
                || (declaration is VariableDeclaratorSyntax && declaration.Parent?.Parent is FieldDeclarationSyntax);
            bool component = Components.Contains(text) && member;
            if (!counter && !component && !NamesItsLetter(declaration, text))
            {
                found.Add($"{where} '{text}'");
            }
        }

        await Assert.That(found).IsEmpty().Because(string.Join('\n', found.Take(40)));
    }

    [Test]
    public async Task RewrittenCodeHasNoTwoLetterPrefixes()
    {
        var found = new List<string>();
        foreach ((string where, SyntaxToken name, SyntaxNode declaration) in Declarations())
        {
            if (ImportsNative(declaration))
            {
                continue;
            }

            string text = name.ValueText.TrimStart('_');
            bool prefixed = text.Length > 2 && char.IsLetter(text[0]) && char.IsLower(text[1]) && char.IsUpper(text[2]);
            if (prefixed && !Words.Contains(text[..2].ToLowerInvariant()))
            {
                found.Add($"{where} '{name.ValueText}'");
            }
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
                const int C = 'c', Q = 1;
                [LibraryImport("fontconfig")] static partial nint FcInit();
                void FcLike() { }
            }
            """;
        var names = Names(CSharpSyntaxTree.ParseText(Page).GetRoot())
            .Select(declared => declared.Name.ValueText)
            .ToList();
        await Assert.That(names).Contains("_ibCount");
        await Assert.That(names).Contains("s");
        await Assert.That(names).Contains("k");
        await Assert.That(names).Contains("OnClick");
        var letters = Names(CSharpSyntaxTree.ParseText(Page).GetRoot())
            .Where(declared => NamesItsLetter(declared.Declaration, declared.Name.ValueText))
            .Select(declared => declared.Name.ValueText)
            .ToList();
        await Assert.That(letters).IsEquivalentTo(["C"]);
        var imports = Names(CSharpSyntaxTree.ParseText(Page).GetRoot())
            .Where(declared => ImportsNative(declared.Declaration))
            .Select(declared => declared.Name.ValueText)
            .ToList();
        await Assert.That(imports).IsEquivalentTo(["FcInit"]);
    }

    // A native library's function, which keeps the library's own name (fontconfig's FcPatternCreate).
    private static bool ImportsNative(SyntaxNode declaration)
    {
        return declaration is MethodDeclarationSyntax method
            && method.AttributeLists
                .SelectMany(list => list.Attributes)
                .Any(attribute => attribute.Name.ToString() is "LibraryImport" or "DllImport");
    }

    // A constant for a letter key, named by its letter: Key.C = 'c'.
    private static bool NamesItsLetter(SyntaxNode declaration, string text)
    {
        return declaration is VariableDeclaratorSyntax { Initializer.Value: LiteralExpressionSyntax literal }
            && literal.Token.Value is char letter
            && char.ToUpperInvariant(letter).ToString() == text;
    }

    private static IEnumerable<(string Where, SyntaxToken Name, SyntaxNode Declaration)> Declarations()
    {
        string? root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "CushtyUI.slnx")))
        {
            root = Path.GetDirectoryName(root);
        }

        if (root == null)
        {
            Skip.Test("not run from the repository");
        }


        foreach (string folder in Rewritten)
        {
            string directory = Path.Combine(root, folder);
            foreach (string file in Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (relative.Contains("/obj/") || relative.Contains("/bin/"))
                {
                    continue;
                }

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
            {
                yield return (name, node);
            }
        }
    }
}
