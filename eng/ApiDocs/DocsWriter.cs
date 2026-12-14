using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace GpuCs.ApiDocs;

/// <summary>A file the generator writes: its path from the repository's root, and its text.</summary>
public sealed record DocFile(string Path, string Text);

/// <summary>A library's doc comments, from the XML file the compiler writes beside it, by member id.</summary>
internal sealed class DocFileComments : DocumentationProvider
{
    private readonly string _path;
    private readonly Dictionary<string, string> _comments;

    public DocFileComments(string path)
    {
        _path = path;
        _comments = XDocument.Load(path).Root?.Element("members")?.Elements("member")
            .Where(member => member.Attribute("name") != null)
            .GroupBy(member => member.Attribute("name")!.Value)
            .ToDictionary(group => group.Key, group => group.First().ToString()) ?? [];
    }

    protected override string? GetDocumentationForSymbol(string documentationMemberID,
        System.Globalization.CultureInfo preferredCulture, CancellationToken cancellationToken = default) =>
        _comments.GetValueOrDefault(documentationMemberID);

    public override bool Equals(object? obj) => obj is DocFileComments other && other._path == _path;

    public override int GetHashCode() => _path.GetHashCode(StringComparison.Ordinal);
}

/// <summary>
/// Writes llms.txt and docs/api from gpu-cs's built libraries and their doc comments. llms.txt is its template,
/// eng/ApiDocs/llms.md, with the lists in it filled in from the code and the app in it copied from samples/Notes,
/// which the solution builds. docs/api is a page a namespace: each public type with its members and their summaries.
/// </summary>
public static partial class DocsWriter
{
    /// <summary>The libraries an app calls, whose public types the docs list.</summary>
    private static readonly string[] Libraries =
        ["GpuCs.Core", "GpuCs.Primitives", "GpuCs.Components", "GpuCs.Desktop", "GpuCs.Text.FreeType"];

    private const string ApiFolder = "docs/api";
    private const string Template = "eng/ApiDocs/llms.md";
    private const string Sample = "samples/Notes";

    /// <summary>What the line under each generated page's title says.</summary>
    private const string Generated =
        "Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.";

    /// <summary>The folder holding GpuCs.slnx, at or above <paramref name="from"/>.</summary>
    public static string FindRoot(string from)
    {
        for (DirectoryInfo? folder = new(from); folder != null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "GpuCs.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException($"No GpuCs.slnx in {from} or above it.");
    }

    /// <summary>Every file the generator writes, from the libraries this program was built with.</summary>
    public static IReadOnlyList<DocFile> Write(string root)
    {
        Api api = Api.Load();
        List<DocFile> files = [new("llms.txt", Llms(root, api)), new($"{ApiFolder}/README.md", Index(api))];
        foreach (IGrouping<string, INamedTypeSymbol> space in api.Types.GroupBy(Namespace)
            .OrderBy(space => space.Key, StringComparer.Ordinal))
        {
            files.AddRange(NamespacePages(api, space.Key, space));
        }

        return files;
    }

    /// <summary>
    /// The files on disk that differ from <paramref name="files"/>: changed, missing, or in docs/api and not written.
    /// </summary>
    public static List<string> Stale(string root, IReadOnlyList<DocFile> files)
    {
        List<string> stale = [];
        foreach (DocFile file in files)
        {
            string full = Path.Combine(root, file.Path);
            if (!File.Exists(full) || File.ReadAllText(full).ReplaceLineEndings("\n") != file.Text)
            {
                stale.Add(file.Path);
            }
        }

        stale.AddRange(Unwritten(root, files));
        return stale;
    }

    /// <summary>The pages in docs/api that <paramref name="files"/> doesn't have: types or namespaces gone.</summary>
    public static List<string> Unwritten(string root, IReadOnlyList<DocFile> files)
    {
        string folder = Path.Combine(root, ApiFolder);
        if (!Directory.Exists(folder))
        {
            return [];
        }

        HashSet<string> written = [.. files.Select(file => file.Path)];
        return [.. Directory.GetFiles(folder, "*.md")
            .Select(path => $"{ApiFolder}/{Path.GetFileName(path)}")
            .Where(path => !written.Contains(path))
            .Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// The calls named in llms.txt's code that no library has: <c>Name(</c> or <c>.Name(</c> in a code span or
    /// block, where Name is no public type or member. A call renamed or removed leaves its name here.
    /// </summary>
    public static List<string> UnknownCalls(string root)
    {
        Api api = Api.Load();
        string text = Llms(root, api);
        HashSet<string> declared = [.. NotGpuCs, .. Regex
            .Matches(text, @"\b(?:void|bool|int|string|class)\s+([A-Z]\w*)")
            .Select(match => match.Groups[1].Value)];
        List<string> unknown = [];
        foreach (string code in CodeIn(text))
        {
            foreach (Match call in CallPattern().Matches(code))
            {
                string name = call.Groups[1].Value;
                bool own = name.EndsWith("Command", StringComparison.Ordinal) || declared.Contains(name);
                if (!own && !api.Names.Contains(name) && !unknown.Contains(name))
                {
                    unknown.Add(name);
                }
            }
        }

        return unknown;
    }

    /// <summary>Calls llms.txt makes that are .NET's or an example's own, not gpu-cs's.</summary>
    private static readonly string[] NotGpuCs = ["RemoveAll", "GetAwaiter", "GetResult", "ReadEvents"];

    [GeneratedRegex(@"(?<![\w])\.?([A-Z][A-Za-z0-9]*)\(")]
    private static partial Regex CallPattern();

    /// <summary>The code in a markdown text: its fenced blocks and its inline spans.</summary>
    private static IEnumerable<string> CodeIn(string text)
    {
        string[] blocks = text.Split("```");
        for (int i = 0; i < blocks.Length; i++)
        {
            bool fenced = i % 2 == 1;
            if (fenced)
            {
                yield return blocks[i];
                continue;
            }

            foreach (Match span in Regex.Matches(blocks[i], "`([^`]+)`"))
            {
                yield return span.Groups[1].Value;
            }
        }
    }

    private static string Namespace(INamedTypeSymbol type) => type.ContainingNamespace.ToDisplayString();

    // llms.txt

    /// <summary>llms.txt: its template with each {{list}} in it filled in.</summary>
    private static string Llms(string root, Api api)
    {
        string template = File.ReadAllText(Path.Combine(root, Template)).ReplaceLineEndings("\n");
        Dictionary<string, string> lists = new()
        {
            ["app"] = App(root),
            ["elements"] = Names(api.PageCalls.Where(Api.MakesElement)),
            ["page"] = Names(api.PageCalls.Where(call => !Api.MakesElement(call))),
            ["settings"] = Names(api.Settings),
            ["container"] = Names(api.ContainerOnly),
            ["icons"] = Names(api.Icons),
            ["colors"] = Names(api.Colors),
        };
        string text = PlaceholderPattern().Replace(template, match =>
        {
            string name = match.Groups[1].Value;
            if (!lists.TryGetValue(name, out string? list))
            {
                throw new InvalidOperationException($"{Template} asks for {{{{{name}}}}}, which isn't a list.");
            }

            return list;
        });
        return text;
    }

    [GeneratedRegex(@"\{\{(\w+)\}\}")]
    private static partial Regex PlaceholderPattern();

    /// <summary>
    /// Names in one code span, a space between, wrapped where a line would pass 118 columns, each line after the
    /// first indented as the first is in the template, two spaces under a bullet.
    /// </summary>
    private static string Names(IEnumerable<ISymbol> members)
    {
        string[] names = [.. members.Select(member => member.Name).Distinct().Order(StringComparer.Ordinal)];
        StringBuilder text = new("`");
        int column = 3;
        for (int i = 0; i < names.Length; i++)
        {
            bool wraps = column + names[i].Length + 1 > 118;
            if (i > 0 && wraps)
            {
                text.Append("\n  ");
                column = 2;
            }
            else if (i > 0)
            {
                text.Append(' ');
                column++;
            }

            text.Append(names[i]);
            column += names[i].Length;
        }

        return text.Append('`').ToString();
    }

    /// <summary>samples/Notes as llms.txt shows it: its three files, as an app beside gpu-cs has them.</summary>
    private static string App(string root)
    {
        string folder = Path.Combine(root, Sample);
        string project = Read(Path.Combine(folder, "Notes.csproj")).Replace("../../", "../gpu-cs/");
        string program = Read(Path.Combine(folder, "Program.cs"));
        string app = Read(Path.Combine(folder, "NotesApp.cs"));
        return $"```xml\n<!-- Notes.csproj -->\n{project}\n```\n\n```csharp\n// Program.cs\n{program}\n\n"
            + $"// NotesApp.cs\n{app}\n```";
    }

    private static string Read(string path) => File.ReadAllText(path).ReplaceLineEndings("\n").TrimEnd('\n');

    // docs/api

    /// <summary>docs/api/README.md: each namespace's page, with its types.</summary>
    private static string Index(Api api)
    {
        StringBuilder text = new();
        text.Append("# gpu-cs API\n\n").Append(Generated).Append("\n\n");
        text.Append("A page a namespace, each public type with its members. llms.txt has the calls a page makes ");
        text.Append("in one list; this has what each takes and does.\n\n");
        foreach (IGrouping<string, INamedTypeSymbol> space in api.Types.GroupBy(Namespace)
            .OrderBy(space => space.Key, StringComparer.Ordinal))
        {
            string types = string.Join(", ", space.Select(TypeName).Order(StringComparer.Ordinal));
            text.Append($"- [{space.Key}]({space.Key}.md): {types}\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// One namespace's page, a line a type with what it is, and a page a type with each member and its summary.
    /// </summary>
    private static IEnumerable<DocFile> NamespacePages(Api api, string space, IEnumerable<INamedTypeSymbol> types)
    {
        StringBuilder text = new();
        text.Append($"# {space}\n\n").Append(Generated).Append("\n\n");
        foreach (INamedTypeSymbol type in types.OrderBy(TypeName, StringComparer.Ordinal))
        {
            string file = $"{space}.{FileName(type)}.md";
            string summary = FirstSentence(api.Summary(type));
            text.Append($"- [{TypeName(type)}]({file}), {Kind(type)}");
            if (summary.Length > 0)
            {
                text.Append(": ").Append(summary);
            }

            text.Append('\n');
            yield return new($"{ApiFolder}/{file}",
                $"# {TypeName(type)}\n\n{Generated}\n\nIn [{space}]({space}.md). {About(api, type)}"
                + Members(api, type));
        }

        yield return new($"{ApiFolder}/{space}.md", text.ToString());
    }

    /// <summary>A summary's first sentence: up to the first full stop and space outside a code span.</summary>
    private static string FirstSentence(string summary)
    {
        bool inCode = false;
        for (int i = 0; i < summary.Length - 1; i++)
        {
            if (summary[i] == '`')
            {
                inCode = !inCode;
            }
            else if (!inCode && summary[i] == '.' && summary[i + 1] == ' ')
            {
                return summary[..(i + 1)];
            }
        }

        return summary;
    }

    /// <summary>A type's members after a blank line, a line each, or nothing if it has none.</summary>
    private static string Members(Api api, INamedTypeSymbol type)
    {
        string members = MemberList(api, type);
        if (members.Length == 0)
        {
            return "";
        }

        return $"\n{members}";
    }

    /// <summary>What a type is and its summary, one line.</summary>
    private static string About(Api api, INamedTypeSymbol type)
    {
        string summary = api.Summary(type);
        if (summary.Length == 0)
        {
            return $"{Capitalised(Kind(type))}.\n";
        }

        return $"{Capitalised(Kind(type))}: {summary}\n";
    }

    private static string Capitalised(string text) => string.Concat(char.ToUpperInvariant(text[0]), text[1..]);

    /// <summary>A type's members, a line each: its signature and summary.</summary>
    private static string MemberList(Api api, INamedTypeSymbol type)
    {
        StringBuilder text = new();
        foreach (ISymbol member in api.Members(type))
        {
            string about = api.Summary(member);
            text.Append($"- `{Signature(member, type)}`");
            if (about.Length > 0)
            {
                text.Append(": ").Append(about);
            }

            text.Append('\n');
        }

        return text.ToString();
    }

    /// <summary>A type's page's name: Element&lt;TMsg&gt; is Element-TMsg, apart from a plain Element.</summary>
    private static string FileName(INamedTypeSymbol type)
    {
        string name = string.Join('.', type.ToDisplayString(TypeFormat).Split('<')[0].Split('.'));
        if (type.TypeParameters.Length == 0)
        {
            return name;
        }

        return $"{name}-{string.Join('-', type.TypeParameters.Select(parameter => parameter.Name))}";
    }

    private static string TypeName(INamedTypeSymbol type) => type.ToDisplayString(TypeFormat);

    /// <summary>What kind of type it is and what it's made from: "sealed class, from UiApp".</summary>
    private static string Kind(INamedTypeSymbol type)
    {
        string kind = type switch
        {
            { IsRecord: true, TypeKind: TypeKind.Struct } => "record struct",
            { IsRecord: true } => "record",
            { TypeKind: TypeKind.Enum } => "enum",
            { TypeKind: TypeKind.Interface } => "interface",
            { TypeKind: TypeKind.Delegate } => "delegate",
            { TypeKind: TypeKind.Struct, IsReadOnly: true } => "readonly struct",
            { TypeKind: TypeKind.Struct } => "struct",
            { IsStatic: true } => "static class",
            { IsAbstract: true } => "abstract class",
            { IsSealed: true } => "sealed class",
            _ => "class",
        };
        INamedTypeSymbol? from = type.BaseType;
        bool plain = from == null || from.SpecialType is SpecialType.System_Object or SpecialType.System_ValueType
            or SpecialType.System_Enum or SpecialType.System_MulticastDelegate;
        if (plain)
        {
            return kind;
        }

        return $"{kind}, from `{from!.ToDisplayString(TypeFormat)}`";
    }

    /// <summary>A member as C# declares it, less its body and its accessibility unless protected.</summary>
    private static string Signature(ISymbol member, INamedTypeSymbol type)
    {
        if (type.TypeKind == TypeKind.Enum)
        {
            return member.Name;
        }

        string signature = member.ToDisplayString(MemberFormat);
        if (member.IsStatic && !type.IsStatic)
        {
            signature = $"static {signature}";
        }

        if (member.DeclaredAccessibility is Accessibility.Protected or Accessibility.ProtectedOrInternal)
        {
            signature = $"protected {signature}";
        }

        return signature;
    }

    private static readonly SymbolDisplayFormat TypeFormat = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

    private static readonly SymbolDisplayFormat MemberFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        memberOptions: SymbolDisplayMemberOptions.IncludeParameters | SymbolDisplayMemberOptions.IncludeType
            | SymbolDisplayMemberOptions.IncludeRef | SymbolDisplayMemberOptions.IncludeConstantValue,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeName
            | SymbolDisplayParameterOptions.IncludeDefaultValue | SymbolDisplayParameterOptions.IncludeParamsRefOut
            | SymbolDisplayParameterOptions.IncludeExtensionThis,
        propertyStyle: SymbolDisplayPropertyStyle.ShowReadWriteDescriptor,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes
            | SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers
            | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <summary>The libraries as Roslyn reads them, with their doc comments, and the lists llms.txt takes.</summary>
    private sealed class Api
    {
        private readonly Compilation _compilation;

        private Api(Compilation compilation, List<INamedTypeSymbol> types)
        {
            _compilation = compilation;
            Types = types;
            INamedTypeSymbol page = Find("GpuCs.UI.ComponentApp");
            INamedTypeSymbol element = Find("GpuCs.UI.Element`1");
            INamedTypeSymbol container = Find("GpuCs.UI.Container`1");
            PageCalls = [.. PageMembers(page)];
            Settings = [.. Members(element).Where(member => !member.IsStatic && Returns(member, element))];
            HashSet<string> settings = [.. Settings.Select(setting => setting.Name)];
            ContainerOnly = [.. Members(container).Where(member => !member.IsStatic && !settings.Contains(member.Name)
                && member.Name != "Dispose" && member is IMethodSymbol or IPropertySymbol)];
            Icons = [.. Members(Find("GpuCs.UI.Icons")).Where(member => member is IFieldSymbol or IPropertySymbol)];
            INamedTypeSymbol colour = Find("GpuCs.ColorF");
            Colors = [.. Members(Find("GpuCs.UI.Theme")).Where(member => !member.IsStatic
                && member is IPropertySymbol property
                && SymbolEqualityComparer.Default.Equals(property.Type, colour))];
            Names = [.. types.Select(type => type.Name), .. types.SelectMany(type => type.GetMembers())
                .Where(member => member.DeclaredAccessibility != Accessibility.Private).Select(member => member.Name)];
        }

        public List<INamedTypeSymbol> Types { get; }

        /// <summary>What a page calls bare: ComponentApp's public and protected members and its bases'.</summary>
        public List<ISymbol> PageCalls { get; }

        /// <summary>Element's settings: what chains after an element call.</summary>
        public List<ISymbol> Settings { get; }

        /// <summary>What a container has that an element hasn't: <c>Below</c>, <c>RowsOnScreen</c>.</summary>
        public List<ISymbol> ContainerOnly { get; }

        public List<ISymbol> Icons { get; }

        /// <summary>The theme's colours, as a page reads them from <c>Colors</c>.</summary>
        public List<ISymbol> Colors { get; }

        /// <summary>Every type's name and member's name in the libraries, for <see cref="UnknownCalls"/>.</summary>
        public HashSet<string> Names { get; }

        public static Api Load()
        {
            string platform = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "";
            List<MetadataReference> references = [];
            List<string> found = [];
            foreach (string path in platform.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string name = Path.GetFileNameWithoutExtension(path);
                DocumentationProvider? docs = null;
                if (Libraries.Contains(name))
                {
                    string xml = Path.ChangeExtension(path, ".xml");
                    if (!File.Exists(xml))
                    {
                        throw new InvalidOperationException($"No doc comments beside {path}: build it first.");
                    }

                    docs = new DocFileComments(xml);
                    found.Add(name);
                }

                references.Add(MetadataReference.CreateFromFile(path, documentation: docs));
            }

            string[] missing = [.. Libraries.Except(found)];
            if (missing.Length > 0)
            {
                throw new InvalidOperationException($"Not referenced: {string.Join(", ", missing)}.");
            }

            // All, not only public: a generated call's comment is its Core method's, which isn't public.
            CSharpCompilationOptions options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
                .WithMetadataImportOptions(MetadataImportOptions.All);
            CSharpCompilation compilation = CSharpCompilation.Create("ApiDocs", references: references,
                options: options);
            List<INamedTypeSymbol> types = [];
            foreach (MetadataReference reference in references)
            {
                if (compilation.GetAssemblyOrModuleSymbol(reference) is IAssemblySymbol assembly
                    && Libraries.Contains(assembly.Name))
                {
                    AddTypes(assembly.GlobalNamespace, types);
                }
            }

            return new Api(compilation, types);
        }

        private static void AddTypes(INamespaceOrTypeSymbol from, List<INamedTypeSymbol> types)
        {
            foreach (INamespaceOrTypeSymbol member in from.GetMembers().OfType<INamespaceOrTypeSymbol>())
            {
                if (member is INamespaceSymbol space)
                {
                    AddTypes(space, types);
                }
                else if (member is INamedTypeSymbol type && type.DeclaredAccessibility == Accessibility.Public
                    && !type.IsImplicitlyDeclared && !type.Name.Contains('<') && !Hidden(type))
                {
                    types.Add(type);
                    AddTypes(type, types);
                }
            }
        }

        public static bool MakesElement(ISymbol call) =>
            call is IMethodSymbol method && method.ReturnType.Name is "Element" or "Container";

        private INamedTypeSymbol Find(string name) =>
            _compilation.GetTypeByMetadataName(name) ?? throw new InvalidOperationException($"No type {name}.");

        private static bool Returns(ISymbol member, INamedTypeSymbol type) =>
            member is IMethodSymbol method
            && SymbolEqualityComparer.Default.Equals(method.ReturnType.OriginalDefinition, type);

        /// <summary>A type's members an app can use, in name order, each name's overloads in signature order.</summary>
        public IEnumerable<ISymbol> Members(INamedTypeSymbol type) => type.GetMembers()
            .Where(member => Shown(member, type))
            .OrderBy(Order)
            .ThenBy(member => member.Name, StringComparer.Ordinal)
            .ThenBy(member => member.ToDisplayString(MemberFormat), StringComparer.Ordinal);

        /// <summary>Constructors, then values, then calls.</summary>
        private static int Order(ISymbol member) => member switch
        {
            IMethodSymbol { MethodKind: MethodKind.Constructor } => 0,
            IFieldSymbol or IPropertySymbol or IEventSymbol => 1,
            _ => 2,
        };

        private IEnumerable<ISymbol> PageMembers(INamedTypeSymbol page)
        {
            HashSet<string> seen = [];
            for (INamedTypeSymbol? type = page; type != null && type.SpecialType != SpecialType.System_Object;
                type = type.BaseType)
            {
                foreach (ISymbol member in Members(type))
                {
                    bool call = member is IMethodSymbol { MethodKind: MethodKind.Ordinary, IsOverride: false }
                        or IPropertySymbol;
                    if (call && !member.IsAbstract && !member.IsVirtual && seen.Add(member.Name))
                    {
                        yield return member;
                    }
                }
            }
        }

        private static bool Shown(ISymbol member, INamedTypeSymbol type)
        {
            bool protectedShown = type.TypeKind == TypeKind.Class && !type.IsSealed && !type.IsStatic;
            bool reachable = member.DeclaredAccessibility switch
            {
                Accessibility.Public => true,
                Accessibility.Protected or Accessibility.ProtectedOrInternal => protectedShown,
                _ => false,
            };
            if (!reachable || member.IsImplicitlyDeclared || Hidden(member) || member is INamedTypeSymbol)
            {
                return false;
            }

            if (member.Name.Contains('<') || member.Name.Contains('$') || ObjectMembers.Contains(member.Name))
            {
                return false;
            }

            return member switch
            {
                IMethodSymbol method => method.MethodKind is MethodKind.Ordinary or MethodKind.Constructor,
                IFieldSymbol field => type.TypeKind != TypeKind.Enum || field.HasConstantValue,
                _ => true,
            };
        }

        private static readonly HashSet<string> ObjectMembers =
            ["Equals", "GetHashCode", "ToString", "EqualityContract", "PrintMembers", "Finalize"];

        /// <summary>[EditorBrowsable(Never)]: there for generated code or the framework, not to be called.</summary>
        private static bool Hidden(ISymbol symbol) => symbol.GetAttributes().Any(attribute =>
            attribute.AttributeClass?.Name == "EditorBrowsableAttribute"
            && attribute.ConstructorArguments is [{ Value: 1 }]);

        /// <summary>The first sentence-or-so of a symbol's doc comment, as one markdown line.</summary>
        public string Summary(ISymbol symbol)
        {
            XElement? comment = Comment(symbol, 0);
            XElement? summary = comment?.Element("summary");
            if (summary == null)
            {
                return "";
            }

            return Regex.Replace(Render(summary), @"\s+", " ").Trim();
        }

        private XElement? Comment(ISymbol symbol, int depth)
        {
            string? xml = symbol.GetDocumentationCommentXml();
            if (string.IsNullOrWhiteSpace(xml))
            {
                return null;
            }

            XElement comment = XElement.Parse(xml);
            XElement? inherit = comment.Element("inheritdoc");
            if (inherit == null || depth > 4)
            {
                return comment;
            }

            ISymbol? from = Inherited(symbol, inherit.Attribute("cref")?.Value);
            if (from == null)
            {
                return comment;
            }

            return Comment(from, depth + 1);
        }

        private ISymbol? Inherited(ISymbol symbol, string? cref)
        {
            if (cref != null)
            {
                return DocumentationCommentId.GetFirstSymbolForDeclarationId(cref, _compilation);
            }

            return symbol switch
            {
                IMethodSymbol method => method.OverriddenMethod,
                IPropertySymbol property => property.OverriddenProperty,
                _ => null,
            };
        }

        private static string Render(XElement element) => string.Concat(element.Nodes().Select(RenderNode));

        private static string RenderNode(XNode node) => node switch
        {
            XText text => text.Value,
            XElement { Name.LocalName: "c" } code => $"`{code.Value}`",
            XElement { Name.LocalName: "see" or "seealso" } see => Reference(see),
            XElement { Name.LocalName: "paramref" or "typeparamref" } name => $"`{name.Attribute("name")?.Value}`",
            XElement { Name.LocalName: "para" } para => $" {Render(para)} ",
            XElement other => Render(other),
            _ => "",
        };

        private static string Reference(XElement see)
        {
            if (see.Value.Length > 0)
            {
                return see.Value;
            }

            if (see.Attribute("langword") is { } word)
            {
                return $"`{word.Value}`";
            }

            string cref = see.Attribute("cref")?.Value ?? see.Attribute("href")?.Value ?? "";
            return $"`{CrefName(cref)}`";
        }

        /// <summary>
        /// A cref as a page would write it: "M:GpuCs.UI.Element`1.Pad(System.Single)" is Pad, a property
        /// "P:GpuCs.UI.Theme.Accent" Theme.Accent, a type its name.
        /// </summary>
        private static string CrefName(string cref)
        {
            string name = Regex.Replace(cref, @"^\w:", "");
            name = Regex.Replace(name, @"\(.*\)$", "");
            name = Regex.Replace(name, @"``?\d+", "");
            string[] parts = name.Split('.');
            bool member = cref.Length > 1 && cref[1] == ':' && cref[0] is 'P' or 'F' or 'E';
            if (member && parts.Length >= 2)
            {
                return $"{parts[^2]}.{parts[^1]}";
            }

            string last = parts[^1];
            if (last == "#ctor" && parts.Length >= 2)
            {
                return $"new {parts[^2]}";
            }

            return last;
        }
    }
}
