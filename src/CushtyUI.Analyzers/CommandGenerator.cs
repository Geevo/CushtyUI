using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CushtyUI.Analyzers;

/// <summary>
/// Makes <c>SaveCommand</c> for a method marked <c>[Command]</c>, <c>void Save()</c>: a property when the method
/// takes nothing or a <c>UiContext</c>, and a method taking the values when it takes one or two more,
/// <c>SelectCommand(section)</c> for <c>Select(Section section)</c>, <c>MoveCommand(card, -1)</c> for
/// <c>Move(int card, int by)</c>. Each command's delegate is a static field, made
/// once, so a page that makes its commands every render allocates nothing for them.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class CommandGenerator : IIncrementalGenerator
{
    private const string AttributeName = "CushtyUI.CommandAttribute";
    private const string ContextName = "CushtyUI.UiContext";

    public static readonly DiagnosticDescriptor Unsupported = new(
        "CUSHTY006",
        "A [Command] method can't be made a command",
        "[Command] {0}: {1}",
        "CushtyUI",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A command calls an instance method that returns void and takes nothing, a UiContext, one or " +
            "two values, or a UiContext and then one or two values, in a partial class; two values are together up " +
            "to 8 bytes, or one is a reference. A value is not a struct with references in it, as a Command is.");

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        IncrementalValuesProvider<CommandMethod> methods = context.SyntaxProvider.ForAttributeWithMetadataName(
            AttributeName,
            static (node, _) => node is MethodDeclarationSyntax,
            static (attribute, _) => Describe((IMethodSymbol)attribute.TargetSymbol, attribute.TargetNode));

        IncrementalValueProvider<ImmutableArray<CommandMethod>> all = methods.Collect();
        context.RegisterSourceOutput(all, static (output, found) => Emit(output, found));
    }

    // With the ? of a reference that may be null, which the plain format leaves out: Show(string? room) is a command
    // that takes null too.
    private static readonly SymbolDisplayFormat ValueFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    private static CommandMethod Describe(IMethodSymbol method, SyntaxNode node)
    {
        INamedTypeSymbol type = method.ContainingType;
        string problem = Problem(method, type);
        bool context = method.Parameters.Length > 0
            && method.Parameters[0].Type.ToDisplayString() == ContextName;
        IEnumerable<IParameterSymbol> values = method.Parameters.Skip(context ? 1 : 0);
        return new CommandMethod(
            type,
            method.Name,
            Accessibility(method.DeclaredAccessibility),
            context,
            [.. values.Select(value => value.Type.ToDisplayString(ValueFormat))],
            [.. values.Select(value => value.Name)],
            problem,
            node.GetLocation());
    }

    private static string Problem(IMethodSymbol method, INamedTypeSymbol type)
    {
        if (method.IsStatic)
        {
            return "it is static; a command calls a method of the page";
        }

        // A click has no one to await the task, as an event has none: the app counts an async void command
        // while it runs and shows what it throws, so that's the form, not an async Task one.
        if (method.ReturnType.Name is "Task" or "ValueTask" && method.ReturnType.ContainingNamespace?.ToDisplayString()
            == "System.Threading.Tasks")
        {
            return $"it returns a {method.ReturnType.Name}; make it async void, as an event handler is: nothing awaits "
                + "a click, and the app counts the command while it runs and shows what it throws";
        }

        if (!method.ReturnsVoid)
        {
            return "it returns a value; a command's method returns void";
        }

        if (method.IsGenericMethod)
        {
            return "it is generic";
        }

        bool context = method.Parameters.Length > 0 && method.Parameters[0].Type.ToDisplayString() == ContextName;
        ITypeSymbol[] values = [.. method.Parameters.Skip(context ? 1 : 0).Select(parameter => parameter.Type)];
        if (values.Length > 2)
        {
            return "it takes more than two values; give it one or two (a row and a step, an index and an enum)";
        }

        ITypeSymbol? holder = values.FirstOrDefault(value => value.IsValueType && HoldsReference(value));
        if (holder != null)
        {
            string instead = holder.ToDisplayString() == "CushtyUI.Command"
                ? "keep the command in a field and have the method run that"
                : "pass an index, an id or a class";
            return $"it takes a {Named(holder)}, a struct with references in it, which a command can't hold; {instead}";
        }

        if (values.Length == 2 && values[0].IsReferenceType && values[1].IsReferenceType)
        {
            return "both its values are references, and a command holds one; pass one, or an index for the other";
        }

        if (values.FirstOrDefault(value => Size(value) > 8) is { } wide)
        {
            return $"it takes a {Named(wide)}, which is more than the 8 bytes a command holds; "
                + "pass an index, or a class";
        }

        if (values.Length == 2 && Size(values[0]) + Size(values[1]) > 8)
        {
            return $"its two values, {Named(values[0])} and {Named(values[1])}, are more than 8 bytes together; "
                + "a command holds two ints, an int and an enum, or a reference and one such value";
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

    private static string Named(ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);

    private static IEnumerable<ITypeSymbol> Fields(ITypeSymbol type) => type.GetMembers()
        .OfType<IFieldSymbol>()
        .Where(field => !field.IsStatic && !field.IsConst)
        // A named tuple's fields are there twice, by their names and as Item1, Item2.
        .Where(field => field.CorrespondingTupleField is not { } item
            || SymbolEqualityComparer.Default.Equals(item, field))
        .Select(field => field.Type);

    private static bool HoldsReference(ITypeSymbol type)
    {
        if (type.IsReferenceType)
        {
            return true;
        }

        // A number's own field is of its own type; a type parameter or a pointer has no fields to look at.
        bool isPlain = type.SpecialType is >= SpecialType.System_Boolean and <= SpecialType.System_Double
            || type.TypeKind != TypeKind.Struct;
        return !isPlain && Fields(type).Any(HoldsReference);
    }

    // The least room a value the command packs takes, as far as it is known here: what isn't counts as nothing and is
    // checked as the command is made.
    private static int Size(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol { TypeKind: TypeKind.Enum, EnumUnderlyingType: { } underlying })
        {
            type = underlying;
        }

        return type.SpecialType switch
        {
            SpecialType.System_Boolean or SpecialType.System_Byte or SpecialType.System_SByte => 1,
            SpecialType.System_Char or SpecialType.System_Int16 or SpecialType.System_UInt16 => 2,
            SpecialType.System_Int32 or SpecialType.System_UInt32 or SpecialType.System_Single => 4,
            SpecialType.System_Int64 or SpecialType.System_UInt64 or SpecialType.System_Double => 8,
            SpecialType.System_DateTime => 8,
            SpecialType.System_Decimal => 16,
            _ => StructSize(type),
        };
    }

    private static int StructSize(ITypeSymbol type)
    {
        // The library's own: a build sees them without their fields.
        switch (type.ToDisplayString())
        {
            case "System.Guid" or "System.DateTimeOffset" or "System.Int128" or "System.UInt128":
                return 16;
        }

        // Fields laid over each other don't add up.
        bool overlaid = type.GetAttributes()
            .Any(attribute => attribute.AttributeClass?.Name == "StructLayoutAttribute");
        return type.TypeKind == TypeKind.Struct && type.SpecialType == SpecialType.None && !overlaid
            ? Fields(type).Sum(Size)
            : 0;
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
        text.AppendLine("// <auto-generated/> by CushtyUI's CommandGenerator, from the [Command] methods.");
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
        const string Command = "global::CushtyUI.Command";
        const string Context = "global::CushtyUI.UiContext";
        foreach (CommandMethod method in methods)
        {
            string name = type.Name + "." + method.Name;
            string field = "s_" + char.ToLowerInvariant(method.Name[0]) + method.Name.Substring(1) + "Command";
            string member = method.Name + "Command";
            if (method.ValueTypes.Length == 0)
            {
                string handler = method.TakesContext
                    ? $"global::System.Action<{self}, {Context}>"
                    : $"global::System.Action<{self}>";
                string call = method.TakesContext
                    ? $"static (target, ui) => target.{method.Name}(ui)"
                    : $"static target => target.{method.Name}()";
                // Made as it's asked for: a hot reload that adds a command runs no static constructor.
                text.AppendLine($"    private static {handler}? {field};");
                string made = $"{field} ??= {Command}.Named<{handler}>({call}, \"{name}\")";
                text.AppendLine($"    /// <summary>Calls <see cref=\"{method.Name}\"/>.</summary>");
                text.AppendLine($"    {method.Access} {Command} {member} => {Command}.Of(this, {made});");
            }
            else
            {
                string types = string.Join(", ", method.ValueTypes);
                string handler = method.TakesContext
                    ? $"global::System.Action<{self}, {Context}, {types}>"
                    : $"global::System.Action<{self}, {types}>";
                string lambdaValues = method.ValueTypes.Length == 1 ? "value" : "first, second";
                string call = method.TakesContext
                    ? $"static (target, ui, {lambdaValues}) => target.{method.Name}(ui, {lambdaValues})"
                    : $"static (target, {lambdaValues}) => target.{method.Name}({lambdaValues})";
                string parameters = string.Join(
                    ", ", method.ValueTypes.Select((type, index) => $"{type} @{method.ValueNames[index]}"));
                string arguments = string.Join(", ", method.ValueNames.Select(valueName => "@" + valueName));
                string refs = string.Join(
                    " and ", method.ValueNames.Select(valueName => $"<paramref name=\"{valueName}\"/>"));
                text.AppendLine($"    private static {handler}? {field};");
                string made = $"{field} ??= {Command}.Named<{handler}>({call}, \"{name}\")";
                text.AppendLine($"    /// <summary>Calls <see cref=\"{method.Name}\"/> with {refs}.</summary>");
                text.AppendLine(
                    $"    {method.Access} {Command} {member}({parameters}) => " +
                    $"{Command}.Of(this, {made}, {arguments});");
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
        string[] valueTypes,
        string[] valueNames,
        string problem,
        Location location)
    {
        public INamedTypeSymbol Type { get; } = type;
        public string Name { get; } = name;
        public string Access { get; } = access;
        public bool TakesContext { get; } = takesContext;
        public string[] ValueTypes { get; } = valueTypes;
        public string[] ValueNames { get; } = valueNames;
        public string Problem { get; } = problem;
        public Location Location { get; } = location;
    }
}
