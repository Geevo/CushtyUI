#:package Microsoft.CodeAnalysis.CSharp@5.0.0
#:property ManagePackageVersionsCentrally=false

// Writes the package's XML comments with only what an app can use. The compiler puts every commented member in the
// file, internal ones too, and an agent or a person reading it would call those. Pack runs it:
//   dotnet run eng/public-help.cs -- <output folder> <library.xml>...
// Each library is the .dll beside its .xml. It writes calls.txt too, one line a call an app can write with what it
// takes and its help's first sentence, to be searched: grep "^Confirm(" calls.txt.
using System.Text.RegularExpressions;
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

var written = new Dictionary<string, XElement>();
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

        written.TryAdd(id, member);
    }

    help.Save(Path.Combine(output, Path.GetFileName(file)), SaveOptions.DisableFormatting);
    Console.WriteLine($"{Path.GetFileName(file)}: {members.Count - dropped} kept, {dropped} left out");
}

var calls = new CallList(all, written);
calls.Write(Path.Combine(output, "calls.txt"));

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

// The calls of a page, the settings chained after one, the enums and the other types, a line each.
internal sealed class CallList(CSharpCompilation all, Dictionary<string, XElement> help)
{
    private static readonly SymbolDisplayFormat Short = SymbolDisplayFormat.MinimallyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    public void Write(string path)
    {
        INamedTypeSymbol command = Type("CushtyUI.Command");
        INamedTypeSymbol view = Type("CushtyUI.View");
        INamedTypeSymbol element = Type("CushtyUI.Element`1").Construct(command);
        List<string> lines =
        [
            "# In a page: bare calls. A string is a text, $\"{count} items\" or Strings.Name; what opens in a using is a Container.",
            .. Bases(view).SelectMany(Members).DistinctBy(Call).Order(StringComparer.Ordinal),
            "",
            "# Chained after a call: what it returns is the element again.",
            .. Members(element).DistinctBy(Call).Order(StringComparer.Ordinal),
            "",
            "# Enums",
            .. Types().Where(type => type.TypeKind == TypeKind.Enum).Select(Enum).Order(StringComparer.Ordinal),
            "",
            "# Types an app makes or is given",
        ];
        IEnumerable<INamedTypeSymbol> made = Types()
            .Where(type => type.TypeKind is TypeKind.Class or TypeKind.Struct && !type.IsGenericType)
            // A page's calls again, on the types under it.
            .Where(type => type.Name is not ("View" or "App" or "UiView" or "UiApp" or "UiComponents"))
            .OrderBy(type => type.Name, StringComparer.Ordinal);
        foreach (INamedTypeSymbol type in made)
        {
            string[] members = [.. Members(type).DistinctBy(Call).Order(StringComparer.Ordinal)];
            if (members.Length > 0)
            {
                lines.Add($"{type.Name}{Said(type)}");
                lines.AddRange(members.Select(member => $"  {type.Name}.{member}"));
            }
        }

        File.WriteAllLines(path, lines);
        Console.WriteLine($"{Path.GetFileName(path)}: {lines.Count} lines, {new FileInfo(path).Length / 1024} KB");
    }

    // What is written of a line: the rest is its help, which overloads that read the same may say differently.
    private static string Call(string line) => line.Split(" - ")[0];

    private INamedTypeSymbol Type(string name) =>
        all.GetTypeByMetadataName(name) ?? throw new InvalidOperationException($"no type {name}");

    private static IEnumerable<INamedTypeSymbol> Bases(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? at = type; at is { SpecialType: SpecialType.None }; at = at.BaseType)
        {
            yield return at;
        }
    }

    private IEnumerable<INamedTypeSymbol> Types() => all.References
        .Select(all.GetAssemblyOrModuleSymbol)
        .OfType<IAssemblySymbol>()
        .Where(library => library.Name.StartsWith("CushtyUI", StringComparison.Ordinal))
        .SelectMany(library => Within(library.GlobalNamespace));

    private static IEnumerable<INamedTypeSymbol> Within(INamespaceSymbol space) => space.GetTypeMembers()
        .Where(type => type.DeclaredAccessibility == Accessibility.Public)
        .Concat(space.GetNamespaceMembers().SelectMany(Within));

    private static string Enum(INamedTypeSymbol type) =>
        $"{type.Name}: {string.Join(", ", type.GetMembers().OfType<IFieldSymbol>().Select(field => field.Name))}";

    // One line a name and what it takes: the overloads for a text, a span and a text with values in it read as one.
    private IEnumerable<string> Members(INamedTypeSymbol type)
    {
        foreach (ISymbol member in type.GetMembers())
        {
            bool open = member.DeclaredAccessibility
                is Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal;
            if (!open || member.IsOverride || member.Name is "Equals" or "GetHashCode" or "Deconstruct" or "<Clone>$")
            {
                continue;
            }

            if (member is IMethodSymbol { MethodKind: MethodKind.Ordinary } method)
            {
                string takes = string.Join(", ", method.Parameters.Where(IsWritten).Select(Parameter));
                yield return $"{method.Name}({takes}){Returned(method)}{Said(method)}";
            }
            else if (member is IPropertySymbol { IsIndexer: false } property)
            {
                yield return $"{property.Name}: {Named(property.Type)}{Said(property)}";
            }
        }
    }

    private static string Returned(IMethodSymbol method) =>
        method.ReturnsVoid || method.ReturnType.Name == "Element" ? "" : $": {Returned(method.ReturnType)}";

    private static bool IsWritten(IParameterSymbol parameter) =>
        !parameter.Name.StartsWith("caller", StringComparison.Ordinal);

    private static string Parameter(IParameterSymbol parameter)
    {
        // The three every call has.
        if (parameter is { HasExplicitDefaultValue: true, Name: "id" or "role" or "label" })
        {
            return parameter.Name + ":";
        }

        string text = $"{Named(parameter.Type)} {parameter.Name}";
        if (!parameter.HasExplicitDefaultValue)
        {
            return text;
        }

        object? value = parameter.ExplicitDefaultValue;
        ISymbol? named = parameter.Type.TypeKind == TypeKind.Enum
            ? parameter.Type.GetMembers().OfType<IFieldSymbol>().FirstOrDefault(field => Equals(field.ConstantValue, value))
            : null;
        string shown = named?.Name ?? value switch
        {
            null => parameter.Type.IsValueType && parameter.Type.Name != "Nullable" ? "default" : "null",
            bool on => on ? "true" : "false",
            string words => $"\"{words}\"",
            _ => FormattableString.Invariant($"{value}"),
        };
        return $"{text} = {shown}";
    }

    // Any text will do for a parameter, but what comes back is what a local's type has to say.
    private static string Returned(ITypeSymbol type) =>
        type.ToDisplayString(Short) is "ReadOnlySpan<char>" ? "ReadOnlySpan<char>" : Named(type);

    private static string Named(ITypeSymbol type)
    {
        string name = type.ToDisplayString(Short);
        name = name.Replace("ReadOnlySpan<char>", "string").Replace("<Command>", "").Replace("<TMsg>", "");
        return name is "UiTextHandler" or "UiLabel" or "Phrase" ? "string" : name;
    }

    private string Said(ISymbol symbol)
    {
        string text = Summary(symbol.OriginalDefinition.GetDocumentationCommentId(), 0);
        return text.Length == 0 ? "" : " - " + text;
    }

    // The first sentence of the member's help, or of the help it takes over.
    private string Summary(string? id, int depth)
    {
        if (id == null || depth > 5 || !help.TryGetValue(id, out XElement? member))
        {
            return "";
        }

        if (member.Element("summary") is not { } summary)
        {
            return Summary(member.Element("inheritdoc")?.Attribute("cref")?.Value, depth + 1);
        }

        string text = Regex.Replace(string.Concat(summary.DescendantNodes().Select(Words)), @"\s+", " ").Trim();
        Match end = Regex.Match(text, @"(?<!e\.g|i\.e)[.](?= [A-Z<])");
        return end.Success ? text[..(end.Index + 1)] : text;
    }

    private static string Words(XNode node) => node switch
    {
        XText text => text.Value,
        XElement { IsEmpty: true } element => Name(element),
        _ => "",
    };

    private static string Name(XElement element)
    {
        string name = (element.Attribute("cref") ?? element.Attribute("name") ?? element.Attribute("langword"))?.Value
            ?? " ";
        name = Regex.Replace(name, @"\(.*|`+\d+", "");
        return name.Contains(':') ? name[(name.LastIndexOf('.') + 1)..] : name;
    }
}
