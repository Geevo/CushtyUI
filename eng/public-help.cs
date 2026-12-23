#:package Microsoft.CodeAnalysis.CSharp@5.0.0
#:property ManagePackageVersionsCentrally=false

// Writes the package's XML comments with only what an app can use. The compiler puts every commented member in the
// file, internal ones too, and an agent or a person reading it would call those. Pack runs it:
//   dotnet run eng/public-help.cs -- <output folder> <library.xml>...
// Each library is the .dll beside its .xml.
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

string output = args[0];
string[] files = args[1..];
Directory.CreateDirectory(output);

IEnumerable<string> platform = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
    .Where(path => Path.GetFileName(path).StartsWith("System.", StringComparison.Ordinal));
IEnumerable<string> libraries = files.Select(file => Path.ChangeExtension(file, ".dll"));
CSharpCompilation all = CSharpCompilation.Create(
    "help",
    references: platform.Concat(libraries).Select(path => MetadataReference.CreateFromFile(path)),
    options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        .WithMetadataImportOptions(MetadataImportOptions.All));

foreach (string file in files)
{
    XDocument help = XDocument.Load(file, LoadOptions.PreserveWhitespace);
    List<XElement> members = [.. help.Descendants("member")];
    int dropped = 0;
    foreach (XElement member in members)
    {
        string id = member.Attribute("name")!.Value;
        ISymbol? symbol = DocumentationCommentId.GetFirstSymbolForDeclarationId(id, all);

        // One not found is an interface's member implemented under its own name, or takes a type of a library that
        // isn't an app's to use.
        if (symbol == null || !IsVisible(symbol))
        {
            // Its line goes with it.
            (member.PreviousNode as XText)?.Remove();
            member.Remove();
            dropped++;
        }
    }

    help.Save(Path.Combine(output, Path.GetFileName(file)), SaveOptions.DisableFormatting);
    Console.WriteLine($"{Path.GetFileName(file)}: {members.Count - dropped} kept, {dropped} left out");
}

// Whether an app can use a member: it and every type round it are public, or protected.
static bool IsVisible(ISymbol symbol)
{
    for (ISymbol? at = symbol; at is not (null or INamespaceSymbol); at = at.ContainingSymbol)
    {
        bool isOpen = at.DeclaredAccessibility
            is Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal;
        if (!isOpen)
        {
            return false;
        }
    }

    return true;
}
