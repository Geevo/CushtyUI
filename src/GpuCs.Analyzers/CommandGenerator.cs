using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GpuCs.Analyzers;

/// <summary>
/// Makes <c>SaveCommand</c> for a method marked <c>[Command]</c>, <c>void Save()</c>: a property when the method
/// takes nothing or a <c>UiContext</c>, and a method taking the value when it takes one more,
/// <c>SelectCommand(section)</c> for <c>Select(Section section)</c>. Each command's delegate is a static field, made
/// once, so a page that makes its commands every render allocates nothing for them.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class CommandGenerator : IIncrementalGenerator
{
    private const string AttributeName = "GpuCs.Desktop.CommandAttribute";
    private const string ContextName = "GpuCs.Desktop.UiContext";

    public static readonly DiagnosticDescriptor Unsupported = new(
        "GPUCS006",
        "A [Command] method can't be made a command",
        "[Command] {0}: {1}",
        "GpuCs",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A command calls an instance method that returns void and takes nothing, a UiContext, a value, " +
            "or a UiContext and then a value, in a partial class.");

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        IncrementalValuesProvider<CommandMethod> methods = context.SyntaxProvider.ForAttributeWithMetadataName(
            AttributeName,
            static (node, _) => node is MethodDeclarationSyntax,
            static (attribute, _) => Describe((IMethodSymbol)attribute.TargetSymbol, attribute.TargetNode));

        IncrementalValueProvider<ImmutableArray<CommandMethod>> all = methods.Collect();
        context.RegisterSourceOutput(all, static (output, found) => Emit(output, found));
    }

    private static CommandMethod Describe(IMethodSymbol method, SyntaxNode node)
    {
        INamedTypeSymbol type = method.ContainingType;
        string problem = Problem(method, type);
        bool context = method.Parameters.Length > 0
            && method.Parameters[0].Type.ToDisplayString() == ContextName;
        IParameterSymbol? value = method.Parameters.Length > (context ? 1 : 0)
            ? method.Parameters[method.Parameters.Length - 1]
            : null;
        return new CommandMethod(
            type,
            method.Name,
            Accessibility(method.DeclaredAccessibility),
            context,
            value?.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            value?.Name,
            problem,
            node.GetLocation());
    }

    private static string Problem(IMethodSymbol method, INamedTypeSymbol type)
    {
        if (method.IsStatic)
        {
            return "it is static; a command calls a method of the page";
        }

        if (!method.ReturnsVoid)
        {
            return "it returns a value; a command's method returns void";
        }

        if (method.IsGenericMethod)
        {
            return "it is generic";
        }

        int values = method.Parameters.Length;
        if (values > 0 && method.Parameters[0].Type.ToDisplayString() == ContextName)
        {
            values--;
        }

        if (values > 1)
        {
            return "it takes more than one value; give it one (a row, an index, an enum)";
        }

        if (method.Parameters.Any(parameter => parameter.RefKind != RefKind.None))
        {
            return "a parameter is ref, in or out";
        }

        // C# says only that the type already has the other one, at whichever it meets second: say which.
        ISymbol? namesake = type.GetMembers(method.Name).FirstOrDefault(member => member is not IMethodSymbol);
        if (namesake != null)
        {
            return $"{type.Name} has a {Kind(namesake)} named {method.Name} too, and a method can't share its name; "
                + $"name the command for what it does ({method.Name}Pressed, Open{method.Name})";
        }

        if (type.GetMembers(method.Name + "Command").FirstOrDefault() is { } taken)
        {
            return $"{type.Name} has a {Kind(taken)} named {method.Name}Command, the name the command is given";
        }

        for (INamedTypeSymbol? nested = type; nested != null; nested = nested.ContainingType)
        {
            bool partial = nested.DeclaringSyntaxReferences.Any(
                reference => reference.GetSyntax() is TypeDeclarationSyntax declaration
                    && declaration.Modifiers.Any(SyntaxKind.PartialKeyword));
            if (!partial)
            {
                return $"{nested.Name} isn't partial; make it partial so the command can be added to it";
            }
        }

        return "";
    }

    private static string Kind(ISymbol member) => member switch
    {
        IFieldSymbol { IsConst: true } => "constant",
        IFieldSymbol => "field",
        IPropertySymbol => "property",
        IEventSymbol => "event",
        INamedTypeSymbol => "type",
        IMethodSymbol => "method",
        _ => "member",
    };

    private static string Accessibility(Accessibility accessibility) => accessibility switch
    {
        Microsoft.CodeAnalysis.Accessibility.Public => "public",
        Microsoft.CodeAnalysis.Accessibility.Internal => "internal",
        Microsoft.CodeAnalysis.Accessibility.Protected => "protected",
        Microsoft.CodeAnalysis.Accessibility.ProtectedOrInternal => "protected internal",
        Microsoft.CodeAnalysis.Accessibility.ProtectedAndInternal => "private protected",
        _ => "private",
    };

    private static void Emit(SourceProductionContext output, ImmutableArray<CommandMethod> found)
    {
        foreach (CommandMethod bad in found.Where(command => command.Problem.Length > 0))
        {
            output.ReportDiagnostic(Diagnostic.Create(Unsupported, bad.Location, bad.Name, bad.Problem));
        }

        IEnumerable<IGrouping<ISymbol?, CommandMethod>> byType = found
            .Where(command => command.Problem.Length == 0)
            .GroupBy(command => command.Type, SymbolEqualityComparer.Default);
        foreach (IGrouping<ISymbol?, CommandMethod> group in byType)
        {
            var type = (INamedTypeSymbol)group.Key!;
            output.AddSource(HintName(type), Source(type, group));
        }
    }

    private static string HintName(INamedTypeSymbol type)
    {
        string name = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
            .Replace("global::", "")
            .Replace('<', '[')
            .Replace('>', ']');
        return name + ".Commands.g.cs";
    }

    private static string Source(INamedTypeSymbol type, IGrouping<ISymbol?, CommandMethod> methods)
    {
        var text = new StringBuilder();
        text.AppendLine("// <auto-generated/> by gpu-cs's CommandGenerator, from the [Command] methods.");
        text.AppendLine("#nullable enable");
        if (!type.ContainingNamespace.IsGlobalNamespace)
        {
            text.AppendLine($"namespace {type.ContainingNamespace.ToDisplayString()};");
        }

        var nesting = new System.Collections.Generic.List<INamedTypeSymbol>();
        for (INamedTypeSymbol? nested = type; nested != null; nested = nested.ContainingType)
        {
            nesting.Insert(0, nested);
        }

        foreach (INamedTypeSymbol nested in nesting)
        {
            string kind = nested.IsRecord ? "record class" : "class";
            if (nested.TypeKind == TypeKind.Struct)
            {
                kind = nested.IsRecord ? "record struct" : "struct";
            }

            string parameters = nested.TypeParameters.Length == 0
                ? ""
                : $"<{string.Join(", ", nested.TypeParameters.Select(parameter => parameter.Name))}>";
            text.AppendLine($"partial {kind} {nested.Name}{parameters}");
            text.AppendLine("{");
        }

        string self = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        const string Command = "global::GpuCs.Desktop.Command";
        const string Context = "global::GpuCs.Desktop.UiContext";
        foreach (CommandMethod method in methods)
        {
            string name = type.Name + "." + method.Name;
            string field = "s_" + char.ToLowerInvariant(method.Name[0]) + method.Name.Substring(1) + "Command";
            string member = method.Name + "Command";
            if (method.ValueType == null)
            {
                string handler = method.TakesContext
                    ? $"global::System.Action<{self}, {Context}>"
                    : $"global::System.Action<{self}>";
                string call = method.TakesContext
                    ? $"static (target, ui) => target.{method.Name}(ui)"
                    : $"static target => target.{method.Name}()";
                text.AppendLine(
                    $"    private static readonly {handler} {field} = {Command}.Named<{handler}>({call}, \"{name}\");");
                text.AppendLine($"    /// <summary>Calls <see cref=\"{method.Name}\"/>.</summary>");
                text.AppendLine($"    {method.Access} {Command} {member} => {Command}.Of(this, {field});");
            }
            else
            {
                string handler = method.TakesContext
                    ? $"global::System.Action<{self}, {Context}, {method.ValueType}>"
                    : $"global::System.Action<{self}, {method.ValueType}>";
                string call = method.TakesContext
                    ? $"static (target, ui, value) => target.{method.Name}(ui, value)"
                    : $"static (target, value) => target.{method.Name}(value)";
                text.AppendLine(
                    $"    private static readonly {handler} {field} = {Command}.Named<{handler}>({call}, \"{name}\");");
                text.AppendLine(
                    $"    /// <summary>Calls <see cref=\"{method.Name}\"/> with " +
                    $"<paramref name=\"{method.ValueName}\"/>.</summary>");
                text.AppendLine(
                    $"    {method.Access} {Command} {member}({method.ValueType} {method.ValueName}) => " +
                    $"{Command}.Of(this, {field}, {method.ValueName});");
            }
        }

        foreach (INamedTypeSymbol _ in nesting)
        {
            text.AppendLine("}");
        }

        return text.ToString();
    }

    private sealed class CommandMethod(
        INamedTypeSymbol type,
        string name,
        string access,
        bool takesContext,
        string? valueType,
        string? valueName,
        string problem,
        Location location)
    {
        public INamedTypeSymbol Type { get; } = type;
        public string Name { get; } = name;
        public string Access { get; } = access;
        public bool TakesContext { get; } = takesContext;
        public string? ValueType { get; } = valueType;
        public string? ValueName { get; } = valueName;
        public string Problem { get; } = problem;
        public Location Location { get; } = location;
    }
}
