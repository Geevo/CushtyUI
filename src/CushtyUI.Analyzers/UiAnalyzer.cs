using System;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace CushtyUI.Analyzers;

/// <summary>
/// Mistakes in code that describes a CushtyUI page, found as it is typed. Each was made in the Gallery and found by a
/// person looking, by the headless check at run time, or by an allocation test, and each message says the fix in
/// CushtyUI's own calls.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class UiAnalyzer : DiagnosticAnalyzer
{
    private const string Category = "CushtyUI";
    private const string Help = "https://cushtyui/docs/analyzers#";

    public static readonly DiagnosticDescriptor StringEachRender = new(
        "CUSHTY001", "A string built every render",
        "{0} builds a new string every time the UI is described, which is every frame something moves; {1}",
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true, helpLinkUri: Help + "CUSHTY001");

    public static readonly DiagnosticDescriptor LiteralColour = new(
        "CUSHTY002", "A colour that isn't the theme's",
        "{0} is the same colour in light and dark and doesn't follow the accent; use the theme's (ui.Theme.Accent, "
            + "Text, MutedText, Surface, Border, Error and the rest), or ColorF.ReadableOn(background) for a colour of "
            + "your own that must read, or keep it in a named field if it is data (a chart series, a label's colour)",
        Category, DiagnosticSeverity.Info, isEnabledByDefault: true, helpLinkUri: Help + "CUSHTY002");

    public static readonly DiagnosticDescriptor GrowFromOne = new(
        "CUSHTY003", "Use Share() to split a row evenly",
        "{0}: a fixed size that grows is a way to split a line by weight alone, whatever the content; Share() says "
            + "so, and Share(2) takes twice the room",
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true, helpLinkUri: Help + "CUSHTY003");

    public static readonly DiagnosticDescriptor NoIdInLoop = new(
        "CUSHTY004", "An element made in a loop without an id",
        "ui.{0} is made in a loop with no Id(): when an item is added, removed or moved the rest take its state "
            + "(focus, hover, typed text, motion) by place; add .Id(...) with something that names the item, its id "
            + "or index",
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true, helpLinkUri: Help + "CUSHTY004");

    public static readonly DiagnosticDescriptor UnnamedIconButton = new(
        "CUSHTY005", "A button with only an icon and no name",
        "{0} shows only an icon, so a screen reader has nothing to say for it and a person nothing to read on hover; "
            + "add .Tooltip(\"...\") with what it does, which names it too, or label: \"...\" for a name with no hint",
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true, helpLinkUri: Help + "CUSHTY005");

    public static readonly DiagnosticDescriptor LambdaEachRender = new(
        "CUSHTY007", "A lambda that allocates every render",
        "{0}",
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true, helpLinkUri: Help + "CUSHTY007");

    public static readonly DiagnosticDescriptor OpenedWithoutUsing = new(
        "CUSHTY009", "A container opened without a using",
        "{0} opens and nothing closes it, so everything after it goes in it; put a using round it, "
            + "whose block is what goes in it",
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true, helpLinkUri: Help + "CUSHTY009");

    public static readonly DiagnosticDescriptor MemberHidesCall = new(
        "CUSHTY011", "A page member named as one of the page's calls",
        "This {1} hides the page's {0}() call: in the page, {0} finds the {1}, so {0}(...) no longer reaches the "
            + "call; give it another name, such as {0}State",
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true, helpLinkUri: Help + "CUSHTY011");

    public static readonly DiagnosticDescriptor ContainerAsElement = new(
        "CUSHTY012", "A container kept as an Element",
        "{0} keeps a container as an Element, which can't go in a using and has no RowsOnScreen or Below; "
            + "declare it a Container",
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true, helpLinkUri: Help + "CUSHTY012");

    public static readonly DiagnosticDescriptor CommandTakesContext = new(
        "CUSHTY013", "A command given the window's context",
        "{0} takes the window's context, which a page's command reaches in bare calls (Now, Focus(\"id\"), "
            + "SetClipboard(text), OpenWindow(...), Context for the rest); drop the parameter",
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true, helpLinkUri: Help + "CUSHTY013");

    public static readonly DiagnosticDescriptor WorkInConstructor = new(
        "CUSHTY014", "Async work started in a page's constructor",
        "{0} starts async work in the constructor, where an await carries on on the thread pool and writes state the "
            + "render reads; start it in Started(ui), which runs as a command does",
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true, helpLinkUri: Help + "CUSHTY014");

    public static readonly DiagnosticDescriptor WaitsOnTask = new(
        "CUSHTY015", "Waiting on a task on the app thread",
        "{0} waits on a task, holding the app thread until it finishes, and an await in the task carries on on the app "
            + "thread, so neither goes on and the window hangs; await it in an async command, or Run(...) it with a "
            + "command for its result",
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true, helpLinkUri: Help + "CUSHTY015");

    public static readonly DiagnosticDescriptor SecondContent = new(
        "CUSHTY016", "A second Content in one render",
        "A second Content(...) in one render: a window shows one content, which it is named after; make this one a "
            + "Column(), or place the page that has its own Content",
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true, helpLinkUri: Help + "CUSHTY016");

    public static readonly DiagnosticDescriptor NotTranslated = new(
        "CUSHTY022", "Words a person reads that aren't translated",
        "\"{0}\" is shown as written in every language: add it to {1}/{2}.txt as a key and pass {1}.{3}",
        Category, DiagnosticSeverity.Info, isEnabledByDefault: true, helpLinkUri: Help + "CUSHTY022");

    public static readonly DiagnosticDescriptor SentenceOfKeys = new(
        "CUSHTY023", "A sentence made of two keys",
        "A sentence made of {0} and {1}: another language may need its words in another order; make the sentence " +
            "one key with holes",
        Category, DiagnosticSeverity.Info, isEnabledByDefault: true, helpLinkUri: Help + "CUSHTY023");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
    [
        NotTranslated,
        SentenceOfKeys,
        StringEachRender,
        LiteralColour,
        GrowFromOne,
        NoIdInLoop,
        UnnamedIconButton,
        LambdaEachRender,
        OpenedWithoutUsing,
        MemberHidesCall,
        ContainerAsElement,
        CommandTakesContext,
        WorkInConstructor,
        WaitsOnTask,
        SecondContent,
    ];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            INamedTypeSymbol? ui = start.Compilation.GetTypeByMetadataName("CushtyUI.Ui`1");
            INamedTypeSymbol? uiView = start.Compilation.GetTypeByMetadataName("CushtyUI.UiView`1");
            INamedTypeSymbol? uiViewCommand = start.Compilation.GetTypeByMetadataName("CushtyUI.UiView");
            INamedTypeSymbol? viewType = start.Compilation.GetTypeByMetadataName("CushtyUI.View`1");
            INamedTypeSymbol? commandViewType = start.Compilation.GetTypeByMetadataName("CushtyUI.View");
            INamedTypeSymbol? uiApp = start.Compilation.GetTypeByMetadataName("CushtyUI.UiApp`1");
            INamedTypeSymbol? uiAppCommand = start.Compilation.GetTypeByMetadataName("CushtyUI.UiApp");
            INamedTypeSymbol? componentApp = start.Compilation.GetTypeByMetadataName("CushtyUI.App`1");
            INamedTypeSymbol? componentAppCommand = start.Compilation.GetTypeByMetadataName("CushtyUI.App");
            INamedTypeSymbol? uiComponents = start.Compilation.GetTypeByMetadataName("CushtyUI.UiComponents");
            INamedTypeSymbol? element = start.Compilation.GetTypeByMetadataName("CushtyUI.Element`1");
            INamedTypeSymbol? container = start.Compilation.GetTypeByMetadataName("CushtyUI.Container`1");
            INamedTypeSymbol? color = start.Compilation.GetTypeByMetadataName("CushtyUI.ColorF");
            if (ui == null || element == null || container == null)
            {
                return; // not a CushtyUI app
            }

            var types = new Types(
                ui, uiView, uiViewCommand, viewType, commandViewType,
                uiApp, uiAppCommand, componentApp, componentAppCommand, uiComponents, element, container, color);
            INamedTypeSymbol? command = start.Compilation.GetTypeByMetadataName("CushtyUI.CommandAttribute");
            start.RegisterOperationAction(
                context =>
                {
                    if (!InCommand(context, command))
                    {
                        InterpolatedString(context, types);
                    }
                },
                OperationKind.InterpolatedString);
            start.RegisterOperationAction(SentenceOfTwoKeys, OperationKind.InterpolatedString);
            if (StringsFolder(start.Options) is (string folder, string source))
            {
                start.RegisterOperationAction(
                    context => Untranslated(context, types, folder, source), OperationKind.Literal);
            }

            start.RegisterOperationAction(context => Invocation(context, types), OperationKind.Invocation);
            start.RegisterOperationAction(
                context =>
                {
                    if (!InCommand(context, command))
                    {
                        Concatenation(context, types);
                    }
                },
                OperationKind.Binary);
            start.RegisterOperationAction(
                context =>
                {
                    if (!InCommand(context, command))
                    {
                        FormattedByACall(context, types);
                    }
                },
                OperationKind.Invocation);
            if (color != null)
            {
                start.RegisterOperationAction(
                    context => Colour(context, types), OperationKind.ObjectCreation, OperationKind.Invocation);
            }

            start.RegisterSyntaxNodeAction(context => Using(context, types), SyntaxKind.UsingStatement);
            start.RegisterOperationAction(context => Lambda(context, types), OperationKind.AnonymousFunction);
            start.RegisterSyntaxNodeAction(
                context => OpenedAndDropped(context, types),
                SyntaxKind.ExpressionStatement,
                SyntaxKind.ArrowExpressionClause);
            start.RegisterSymbolAction(context => HidesCall(context, types), SymbolKind.NamedType);
            start.RegisterOperationAction(context => KeptAsElement(context, types), OperationKind.Conversion);
            start.RegisterOperationAction(context => StartedInConstructor(context, types), OperationKind.Invocation);
            start.RegisterOperationAction(context => TwoContents(context, types), OperationKind.MethodBody);
            start.RegisterOperationAction(
                Waits, OperationKind.Invocation, OperationKind.PropertyReference);
            INamedTypeSymbol? uiContext = start.Compilation.GetTypeByMetadataName("CushtyUI.UiContext");
            if (command != null && uiContext != null)
            {
                start.RegisterSymbolAction(
                    context => TakesContext(context, types, command, uiContext), SymbolKind.Method);
            }
        });
    }

    // In a [Command] method, which runs once a click: a string made there is not one each render.
    private static bool InCommand(OperationAnalysisContext context, INamedTypeSymbol? command) =>
        command != null && context.ContainingSymbol is IMethodSymbol method
            && method.GetAttributes()
                .Any(attribute => SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, command));

    private sealed class Types(
        INamedTypeSymbol ui,
        INamedTypeSymbol? uiView,
        INamedTypeSymbol? uiViewCommand,
        INamedTypeSymbol? viewType,
        INamedTypeSymbol? commandViewType,
        INamedTypeSymbol? uiApp,
        INamedTypeSymbol? uiAppCommand,
        INamedTypeSymbol? componentApp,
        INamedTypeSymbol? componentAppCommand,
        INamedTypeSymbol? uiComponents,
        INamedTypeSymbol element,
        INamedTypeSymbol container,
        INamedTypeSymbol? color)
    {
        public bool IsUi(ITypeSymbol? type)
        {
            ITypeSymbol? definition = type?.OriginalDefinition;
            return SymbolEqualityComparer.Default.Equals(definition, ui)
                || (uiView != null && SymbolEqualityComparer.Default.Equals(definition, uiView))
                || (uiViewCommand != null && SymbolEqualityComparer.Default.Equals(definition, uiViewCommand))
                || (viewType != null && SymbolEqualityComparer.Default.Equals(definition, viewType))
                || (commandViewType != null
                    && SymbolEqualityComparer.Default.Equals(definition, commandViewType))
                || (uiApp != null && SymbolEqualityComparer.Default.Equals(definition, uiApp))
                || (uiAppCommand != null && SymbolEqualityComparer.Default.Equals(definition, uiAppCommand))
                || (componentApp != null && SymbolEqualityComparer.Default.Equals(definition, componentApp))
                || (componentAppCommand != null
                    && SymbolEqualityComparer.Default.Equals(definition, componentAppCommand))
                || (uiComponents != null && SymbolEqualityComparer.Default.Equals(definition, uiComponents));
        }

        // An element or a container: a container takes every setting an element does.
        public bool IsElement(ITypeSymbol? type) =>
            SymbolEqualityComparer.Default.Equals(type?.OriginalDefinition, element) || IsContainer(type);

        public bool IsContainer(ITypeSymbol? type) =>
            SymbolEqualityComparer.Default.Equals(type?.OriginalDefinition, container);

        public bool IsColour(ITypeSymbol? type) =>
            color != null && SymbolEqualityComparer.Default.Equals(type, color);

        public bool IsUiCall(IMethodSymbol method) => IsUi(method.ContainingType) || IsElement(method.ContainingType);
    }

    // The app's Strings folder and source language, when it has one: CUSHTY022 only speaks in an app that translates.
    private static (string Folder, string Source)? StringsFolder(AnalyzerOptions options)
    {
        foreach (AdditionalText file in options.AdditionalFiles)
        {
            if (options.AnalyzerConfigOptionsProvider.GetOptions(file)
                    .TryGetValue("build_metadata.AdditionalFiles.CushtyStrings", out string? folder)
                && !string.IsNullOrWhiteSpace(folder))
            {
                bool named = options.AnalyzerConfigOptionsProvider.GlobalOptions
                    .TryGetValue("build_property.CushtySourceLanguage", out string? tag);
                string source = named && !string.IsNullOrWhiteSpace(tag) ? tag!.Trim() : "en";
                return (folder.Trim(), source);
            }
        }

        return null;
    }

    // What a parameter that takes words a person reads is called.
    private static readonly ImmutableHashSet<string> ShownWords = ImmutableHashSet.Create(
        StringComparer.Ordinal, "text", "label", "title", "placeholder", "tooltip", "hint", "description", "heading");

    // CUSHTY022: a literal with letters passed as visible text, Text("Save"), Button("Add", ...), label: "Close", in an
    // app with a Strings folder.
    private static void Untranslated(OperationAnalysisContext context, Types types, string folder, string source)
    {
        var literal = (ILiteralOperation)context.Operation;
        if (literal.ConstantValue.Value is not string words || !words.Any(char.IsLetter)
            || UiArgument(types, literal, out _) is not { Parameter: { } parameter }
            || !ShownWords.Contains(parameter.Name))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(
            NotTranslated, literal.Syntax.GetLocation(), words, folder, source, KeyFor(words)));
    }

    // "Add note" as a key: AddNote.
    private static string KeyFor(string words)
    {
        var key = new StringBuilder();
        bool upper = true;
        foreach (char letter in words)
        {
            if (!char.IsLetterOrDigit(letter))
            {
                upper = true;
                continue;
            }

            if (key.Length == 0 && char.IsDigit(letter))
            {
                key.Append('_');
            }

            key.Append(upper ? char.ToUpperInvariant(letter) : letter);
            upper = false;
            if (key.Length >= 32)
            {
                break;
            }
        }

        return key.ToString();
    }

    // CUSHTY023: $"{Strings.New} {Strings.Messages}", one sentence from two keys.
    private static void SentenceOfTwoKeys(OperationAnalysisContext context)
    {
        var interpolated = (IInterpolatedStringOperation)context.Operation;
        string? first = null;
        foreach (IInterpolatedStringContentOperation part in interpolated.Parts)
        {
            // A hole is an interpolation, or, where a handler takes the string, its AppendFormatted call.
            IOperation? value = part switch
            {
                IInterpolationOperation hole => hole.Expression,
                IInterpolatedStringAppendOperation { AppendCall: IInvocationOperation { Arguments.Length: > 0 } call }
                    => call.Arguments[0].Value,
                _ => null,
            };
            if (value == null || KeyOf(value) is not string key)
            {
                continue;
            }

            if (first == null)
            {
                first = key;
                continue;
            }

            context.ReportDiagnostic(Diagnostic.Create(SentenceOfKeys, interpolated.Syntax.GetLocation(), first, key));
            return;
        }
    }

    // Strings.Save or Strings.RemoveNote(name): a member of a class the Strings generator wrote (one holding a
    // StringBook).
    private static string? KeyOf(IOperation value)
    {
        while (value is IConversionOperation conversion)
        {
            value = conversion.Operand;
        }

        ISymbol? member = value switch
        {
            IPropertyReferenceOperation property => property.Property,
            IInvocationOperation call => call.TargetMethod,
            _ => null,
        };
        INamedTypeSymbol? type = member?.ContainingType;
        if (type == null || !member!.IsStatic)
        {
            return null;
        }

        bool generated = type.GetMembers("_book").OfType<IFieldSymbol>()
            .Any(field => field.Type.Name == "StringBook");
        return generated ? $"{type.Name}.{member.Name}" : null;
    }

    // The argument of a ui call that a value is, itself or one branch of a ? : or a ??. Null if it's none.
    private static IArgumentOperation? UiArgument(Types types, IOperation value, out bool branch)
    {
        branch = false;
        IOperation? at = value.Parent;
        while (at is IConversionOperation or IConditionalOperation or ICoalesceOperation or IParenthesizedOperation)
        {
            branch |= at is IConditionalOperation or ICoalesceOperation;
            at = at.Parent;
        }

        return at is IArgumentOperation { Parent: IInvocationOperation call } argument
            && types.IsUiCall(call.TargetMethod)
            && call.TargetMethod.Name != "SetClipboard" // copied when asked for, whoever calls it, not each render
                ? argument
                : null;
    }

    // CUSHTY001: $"..." that becomes a string, passed to the UI. Straight into ui.Text it binds to the handler, which
    // formats into the frame's buffer; in a ?: or ?? it is a string first.
    private static void InterpolatedString(OperationAnalysisContext context, Types types)
    {
        var interpolated = (IInterpolatedStringOperation)context.Operation;
        HolesMakingStrings(context, types, interpolated);
        if (interpolated.ConstantValue.HasValue || interpolated.Type?.SpecialType != SpecialType.System_String)
        {
            return;
        }

        if (UiArgument(types, interpolated, out bool branch) is not { Parent: IInvocationOperation call } argument)
        {
            return;
        }

        string name = call.TargetMethod.Name;
        bool span = TakesSpan(call.TargetMethod, argument.Parameter);
        string how;
        if (name is "Text" or "Span" && branch)
        {
            how = $"{name}($\"...\") formats with nothing allocated only when the $\"...\" is its whole argument, "
                + $"so call ui.{name} in each branch: if (...) {name}(\"...\"); else {name}($\"...\");";
        }
        else if (argument.Parameter?.Name == "label" && !span)
        {
            how = "label: formats $\"...\" into the render's own text only when the $\"...\" is its whole argument, "
                + $"so chain a name chosen between two: {name}(...).Label(busy ? \"...\" : Format($\"...\"))";
        }
        else if (span)
        {
            how = $"Format($\"...\") formats into the render's own text with nothing allocated: "
                + $"{name}(..., Format($\"...\"))";
        }
        else
        {
            how = $"{name} keeps a string, so make it once: a field set when the value changes, or a static array "
                + $"for a fixed set ({name}(Names[i]))";
        }

        Location location = interpolated.Syntax.GetLocation();
        context.ReportDiagnostic(Diagnostic.Create(StringEachRender, location, $"$\"...\" passed to {name}", how));
    }

    // The parameter is a span, or the method has an overload taking a span there (Label(string) and Label(span)).
    private static bool TakesSpan(IMethodSymbol method, IParameterSymbol? parameter)
    {
        if (parameter is null)
        {
            return false;
        }

        if (parameter.Type is INamedTypeSymbol { Name: "ReadOnlySpan" })
        {
            return true;
        }

        foreach (ISymbol member in method.ContainingType.GetMembers(method.Name))
        {
            if (member is IMethodSymbol overload && overload.Parameters.Length == method.Parameters.Length
                && overload.Parameters[parameter.Ordinal].Type is INamedTypeSymbol { Name: "ReadOnlySpan" })
            {
                return true;
            }
        }

        return false;
    }

    // CUSHTY001 too: "Total: " + n passed to the UI is a new string each render, as $"..." into a string is; the
    // $"..." the call takes as its whole argument is formatted into the render's own text instead.
    private static void Concatenation(OperationAnalysisContext context, Types types)
    {
        var binary = (IBinaryOperation)context.Operation;
        if (binary.OperatorKind != BinaryOperatorKind.Add
            || binary.Type?.SpecialType != SpecialType.System_String
            || binary.ConstantValue.HasValue)
        {
            return;
        }

        if (UiArgument(types, binary, out bool branch) is not { Parent: IInvocationOperation call } argument)
        {
            return;
        }

        string name = call.TargetMethod.Name;
        bool span = TakesSpan(call.TargetMethod, argument.Parameter);
        string how;
        if (name is "Text" or "Span" && !branch)
        {
            how = $"write it as one $\"...\" with the values in holes, {name}($\"Total: {{n}}\"), and it is "
                + "formatted into the render's own text";
        }
        else if (span)
        {
            how = $"write it as Format($\"...\") with the values in holes: "
                + $"{name}(..., Format($\"Total: {{n}}\"))";
        }
        else
        {
            how = $"{name} keeps a string, so make it once: a field set when the value changes";
        }

        Location location = binary.Syntax.GetLocation();
        string what = $"{binary.Syntax} passed to {name}";
        context.ReportDiagnostic(Diagnostic.Create(StringEachRender, location, what, how));
    }

    // CUSHTY001 too: a call that formats a string, passed straight to the UI: n.ToString(), string.Format,
    // string.Concat, string.Join, FormattableString.Invariant. Only these, by name: a method of the app's own may
    // return a kept string, and following it in would be a guess. A string's ToString is itself and an enum's a
    // kept name, so they pass.
    private static void FormattedByACall(OperationAnalysisContext context, Types types)
    {
        var made = (IInvocationOperation)context.Operation;
        IMethodSymbol method = made.TargetMethod;
        if (method.ReturnType.SpecialType != SpecialType.System_String || !Formats(made))
        {
            return;
        }

        if (UiArgument(types, made, out _) is not { Parent: IInvocationOperation call } argument)
        {
            return;
        }

        string name = call.TargetMethod.Name;
        string how;
        ITypeSymbol? taken = argument.Parameter?.Type;
        if (taken is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            taken = nullable.TypeArguments[0];
        }

        if (taken?.Name == "ElementId")
        {
            how = "pass the value itself, id: row.Id: a number, a string or a Guid is an id with nothing made";
        }
        else if (TakesSpan(call.TargetMethod, argument.Parameter) || name is "Text" or "Span")
        {
            how = $"pass the $\"...\" itself, {name}($\"{{n}}%\"), or with a culture, {WithCulture(name)}, and it is "
                + "formatted into the render's own text";
        }
        else
        {
            how = $"{name} keeps a string, so make it once: a field set when the value changes";
        }

        string what = $"{made.Syntax} passed to {name}";
        context.ReportDiagnostic(Diagnostic.Create(StringEachRender, made.Syntax.GetLocation(), what, how));
    }

    private static bool Formats(IInvocationOperation made)
    {
        IMethodSymbol method = made.TargetMethod;
        if (method.Name == "ToString")
        {
            ITypeSymbol? value = made.Instance?.Type;
            return value != null && value.SpecialType != SpecialType.System_String && value.TypeKind != TypeKind.Enum;
        }

        string type = method.ContainingType.ToDisplayString();
        return (type == "string" && method.Name is "Format" or "Concat" or "Join")
            || (type == "System.FormattableString" && method.Name is "Invariant" or "CurrentCulture");
    }

    // How a call takes a $"..." formatted in a culture: Text takes the culture first, the rest a Format of it.
    // UiAnalyzerTests.TheCodeTheAdviceSuggestsCompiles compiles each form.
    private static string WithCulture(string name) => name == "Text"
        ? "Text(culture, $\"...\")"
        : $"{name}(Format(culture, $\"...\"), ...)";

    // CUSHTY001 too: {x.ToString(...)} in a hole of a $"..." the UI formats itself makes the string the handler is
    // there to avoid; the hole takes the format after a colon, and a culture goes first: ui.Text(culture, $"{x:N1}").
    private static void HolesMakingStrings(
        OperationAnalysisContext context, Types types, IInterpolatedStringOperation interpolated)
    {
        IOperation? at = interpolated.Parent;
        while (at is IConversionOperation or IParenthesizedOperation or IInterpolatedStringHandlerCreationOperation)
        {
            at = at.Parent;
        }

        if (at is not IArgumentOperation { Parent: IInvocationOperation call } || !types.IsUiCall(call.TargetMethod))
        {
            return;
        }

        foreach (IInterpolatedStringContentOperation part in interpolated.Parts)
        {
            IOperation? hole = part switch
            {
                IInterpolationOperation interpolation => interpolation.Expression,
                IInterpolatedStringAppendOperation { AppendCall: IInvocationOperation append }
                    when append.Arguments.Length > 0 => append.Arguments[0].Value,
                _ => null,
            };
            if (part is IInterpolatedStringAppendOperation
                {
                    AppendCall: IInvocationOperation { TargetMethod: { IsGenericMethod: true } formatted },
                }
                && MakesAString(formatted.TypeArguments[0]))
            {
                string value = $"{part.Syntax} in $\"...\" passed to {call.TargetMethod.Name}";
                string fix = $"it's {KindMakingAString(formatted.TypeArguments[0])}; put the values it's made of in "
                    + "the holes and they are formatted into the render's own text, or keep a string made when it "
                    + "changes";
                context.ReportDiagnostic(Diagnostic.Create(StringEachRender, part.Syntax.GetLocation(), value, fix));
                continue;
            }

            while (hole is IConversionOperation conversion)
            {
                hole = conversion.Operand;
            }

            if (hole is not IInvocationOperation { TargetMethod.Name: "ToString" } made || made.Instance == null)
            {
                continue;
            }

            string how = made.Arguments.Length == 0
                ? "put the value itself in the hole, {value}, and it is formatted into the render's own text"
                : "put the value in the hole with its format after a colon, {value:format}, with a culture "
                    + $"{WithCulture(call.TargetMethod.Name)}, and it is formatted into the render's own text";
            string what = $"{made.Syntax} in $\"...\" passed to {call.TargetMethod.Name}";
            context.ReportDiagnostic(Diagnostic.Create(StringEachRender, made.Syntax.GetLocation(), what, how));
        }
    }

    // A value the text handler formats through its ToString, where that builds a string each time: the one the
    // compiler writes for a record, a tuple's and an anonymous type's, and a struct's with no ToString of its own
    // (boxed to call object's). A class's or a record's own ToString may return a kept string, and a number or a date
    // formats into the text itself.
    private static bool MakesAString(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol named
            || type.SpecialType is SpecialType.System_String or SpecialType.System_Char or SpecialType.System_Boolean
            || type.TypeKind == TypeKind.Enum
            || type.AllInterfaces.Any(face => face.ToDisplayString() == "System.ISpanFormattable"))
        {
            return false;
        }

        if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return MakesAString(named.TypeArguments[0]);
        }

        return (named.IsRecord && CompilerWritesToString(named))
            || named.IsTupleType
            || named.IsAnonymousType
            || (named.IsValueType && !named.IsRecord && !OwnToString(named));
    }

    // A record's ToString the compiler wrote, listing its members, not one written for it: that may return a kept
    // string, as a class's own may. The nearest in the record or a record it derives from is the one called (a
    // derived record writes none past a base's sealed one).
    private static bool CompilerWritesToString(INamedTypeSymbol record)
    {
        for (INamedTypeSymbol? type = record; type is { IsRecord: true }; type = type.BaseType)
        {
            IMethodSymbol? toString = type.GetMembers("ToString").OfType<IMethodSymbol>()
                .FirstOrDefault(method => method.Parameters.Length == 0);
            if (toString != null)
            {
                return toString.IsImplicitlyDeclared;
            }
        }

        return true;
    }

    private static bool OwnToString(INamedTypeSymbol type) =>
        type.GetMembers("ToString").OfType<IMethodSymbol>().Any(method => method.Parameters.Length == 0);

    private static string KindMakingAString(ITypeSymbol type) => type switch
    {
        INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable =>
            KindMakingAString(nullable.TypeArguments[0]),
        INamedTypeSymbol { IsRecord: true } => "a record, whose ToString builds a string each call",
        INamedTypeSymbol { IsTupleType: true } => "a tuple, whose ToString builds a string each call",
        INamedTypeSymbol { IsAnonymousType: true } => "an anonymous type, whose ToString builds a string each call",
        _ => "a struct with no ToString of its own, boxed to call object's",
    };

    private static void Invocation(OperationAnalysisContext context, Types types)
    {
        var call = (IInvocationOperation)context.Operation;
        IMethodSymbol method = call.TargetMethod;
        if (!types.IsUiCall(method))
        {
            return;
        }

        // CUSHTY003: Width(1).Grow() or Grow().Width(1), and Height alike.
        if (method.Name is "Grow" or "Width" or "Height"
            && call.Instance is IInvocationOperation inner
            && types.IsElement(inner.TargetMethod.ContainingType))
        {
            IInvocationOperation? size = null;
            IInvocationOperation? grow = null;
            if (method.Name == "Grow")
            {
                size = inner;
                grow = call;
            }
            else if (inner.TargetMethod.Name == "Grow")
            {
                size = call;
                grow = inner;
            }

            if (size != null && grow != null && size.TargetMethod.Name is "Width" or "Height" && size != grow
                && size.Arguments.Length == 1 && OneOrLess(size.Arguments[0].Value)
                && ParentAxis(call.Syntax) is var axis
                && (size.TargetMethod.Name == "Width" ? axis != "Column" : axis == "Column"))
            {
                string what = $"{size.TargetMethod.Name}({Text(size.Arguments[0].Value)}).Grow()";
                context.ReportDiagnostic(Diagnostic.Create(GrowFromOne, call.Syntax.GetLocation(), what));
            }
        }

        // CUSHTY004: an element made on ui in a loop, with no id in its chain or on the local it is kept in.
        // Open and Within take an element made already, which is the one that needs the id.
        if (types.IsUi(method.ContainingType) && types.IsElement(method.ReturnType) && !SetsId(method)
            && !method.Parameters.Any(parameter => types.IsElement(parameter.Type))
            && call.Syntax is InvocationExpressionSyntax syntax
            && LoopAround(syntax) is { } loop
            && !HasId(syntax, loop, context.Operation.SemanticModel!))
        {
            context.ReportDiagnostic(Diagnostic.Create(NoIdInLoop, syntax.GetLocation(), method.Name));
        }

        // CUSHTY005: Button("", click) or icon-only Button(icon, click), with no label: and no name in its chain.
        if (types.IsUi(method.ContainingType) && method.Name == "Button"
            && call.Syntax is InvocationExpressionSyntax button
            && SaysNothing(call, "text")
            && SaysNothing(call, "label")
            && !ChainHas(button, "Label", "Tooltip"))
        {
            context.ReportDiagnostic(Diagnostic.Create(UnnamedIconButton, button.GetLocation(), "This button"));
        }
    }

    // A call's argument for the parameter named so is missing, left out, empty or null: the icon-only Button has no
    // text, and label: left out is its default.
    private static bool SaysNothing(IInvocationOperation call, string parameter)
    {
        IArgumentOperation? argument = call.Arguments.FirstOrDefault(given => given.Parameter?.Name == parameter);
        return argument == null
            || argument.ArgumentKind == ArgumentKind.DefaultValue
            || Unwrap(argument.Value).ConstantValue is { HasValue: true, Value: "" or null };
    }

    // CUSHTY002: ColorF made from literals, passed straight to an element.
    private static void Colour(OperationAnalysisContext context, Types types)
    {
        IOperation made = context.Operation;
        bool literal = made switch
        {
            IObjectCreationOperation creation => types.IsColour(creation.Type)
                && creation.Arguments.All(argument =>
                    argument.Value.ConstantValue.HasValue || argument.ArgumentKind == ArgumentKind.DefaultValue),
            IInvocationOperation invocation => types.IsColour(invocation.TargetMethod.ContainingType)
                && invocation.TargetMethod.IsStatic
                && invocation.TargetMethod.Name is "FromRgb" or "Hex"
                && invocation.Arguments.All(argument =>
                    argument.Value.ConstantValue.HasValue
                    || argument.ArgumentKind == ArgumentKind.DefaultValue
                    || argument.Value is IConversionOperation { Operand.ConstantValue.HasValue: true }),
            _ => false,
        };
        if (!literal)
        {
            return;
        }

        IOperation? at = made.Parent;
        while (at is IConversionOperation or IParenthesizedOperation)
        {
            at = at.Parent;
        }

        // A shadow is a darkening, the same in either theme.
        if (at is IArgumentOperation { Parent: IInvocationOperation call }
            && types.IsElement(call.TargetMethod.ContainingType)
            && !call.TargetMethod.Name.StartsWith("Shadow", System.StringComparison.Ordinal))
        {
            context.ReportDiagnostic(
                Diagnostic.Create(LiteralColour, made.Syntax.GetLocation(), made.Syntax.ToString()));
        }
    }

    // CUSHTY007: a lambda in a method that describes UI (one taking a Ui) that captures something. Capturing a local
    // or parameter, C# makes the closure where that variable's scope starts, so every render pays for it whether or
    // not the lambda's line runs (an app's composer, 24 B a render it didn't change); capturing only this,
    // a new delegate each time the line runs (List.Find(x => x.Id == _id) in a shell, 936 B a render).
    private static void Lambda(OperationAnalysisContext context, Types types)
    {
        var lambda = (IAnonymousFunctionOperation)context.Operation;
        if (lambda.Symbol.IsStatic)
        {
            return;
        }

        var method = context.ContainingSymbol as IMethodSymbol;
        while (method is { MethodKind: MethodKind.LocalFunction or MethodKind.AnonymousFunction })
        {
            method = method.ContainingSymbol as IMethodSymbol;
        }

        if (method == null || !method.Parameters.Any(parameter => types.IsUi(parameter.Type)))
        {
            return;
        }

        // Only the outermost lambda: one inside it is made when it runs, not when the method does.
        for (IOperation? at = lambda.Parent; at != null; at = at.Parent)
        {
            if (at is IAnonymousFunctionOperation or ILocalFunctionOperation)
            {
                return;
            }
        }

        DataFlowAnalysis? flow = lambda.SemanticModel!.AnalyzeDataFlow(lambda.Syntax);
        if (flow == null || !flow.Succeeded)
        {
            return;
        }

        var captured = flow.CapturedInside
            .Where(variable => !variable.Locations.Any(location => lambda.Syntax.Span.Contains(location.SourceSpan)))
            .ToList();
        bool usesThis = flow.ReadInside.Any(variable => variable is IParameterSymbol { IsThis: true })
            || lambda.Body.Descendants().Any(operation => operation is IInstanceReferenceOperation);
        captured.RemoveAll(variable => variable is IParameterSymbol { IsThis: true });
        string where = method.Name;
        string message;
        if (captured.Count > 0)
        {
            string names = string.Join(", ", captured.Select(variable => variable.Name));
            string whose = captured.Count == 1 ? "that variable's" : "those variables'";
            message = $"This lambda uses {names} from {where}, so C# makes a closure for it where {whose} scope "
                + "starts, every render, whether or not this line runs; "
                + "use a loop instead of a call taking a lambda (Find, Any, Where), or move the code that makes the "
                + "lambda into a method of its own so the closure is made only when it's called";
        }
        else if (usesThis)
        {
            message = $"This lambda uses the page, so each time this line runs in {where} it makes a new delegate; "
                + "use a loop instead of a call taking a lambda (Find, Any, Where), a [Command] method for a click, "
                + "or a delegate made once in a field";
        }
        else
        {
            return; // captures nothing: C# makes it once and keeps it
        }

        context.ReportDiagnostic(Diagnostic.Create(LambdaEachRender, lambda.Syntax.GetLocation(), message));
    }

    // CUSHTY009: ui.Row(gap: 8); as a statement of its own. The row opens as it's made and its element, which closes
    // it, is thrown away: what follows goes in the row until the frame ends with the run-time error naming it.
    // The body of void Bar() => Row(8); is such a statement too.
    private static void OpenedAndDropped(SyntaxNodeAnalysisContext context, Types types)
    {
        ExpressionSyntax? dropped = context.Node switch
        {
            ExpressionStatementSyntax statement => statement.Expression,
            ArrowExpressionClauseSyntax body when ReturnsNothing(body) => body.Expression,
            _ => null,
        };
        if (dropped is not InvocationExpressionSyntax element)
        {
            return;
        }

        // Open(element) always opens it, and returns it for the using that closes it.
        if (context.SemanticModel.GetSymbolInfo(element, context.CancellationToken).Symbol is IMethodSymbol
            {
                Name: "Open" or "Within",
                Parameters.Length: 1,
            } open
            && types.IsElement(open.ReturnType) && types.IsElement(open.Parameters[0].Type))
        {
            string made = OpenedCall(element) is InvocationExpressionSyntax opened
                && MadeBy(context, opened) is { } root
                ? open.Name + "(" + root + "())"
                : open.Name + "(...)";
            context.ReportDiagnostic(Diagnostic.Create(OpenedWithoutUsing, element.GetLocation(), made));
            return;
        }

        if (!types.IsElement(context.SemanticModel.GetTypeInfo(element, context.CancellationToken).Type))
        {
            return;
        }

        ExpressionSyntax expression = element;
        while (expression is InvocationExpressionSyntax invocation)
        {
            ISymbol? symbol = context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol;
            if (symbol is not IMethodSymbol call)
            {
                return;
            }

            if (Opens(call))
            {
                string made = call.Name + "()";
                context.ReportDiagnostic(Diagnostic.Create(OpenedWithoutUsing, element.GetLocation(), made));
                return;
            }

            if (invocation.Expression is not MemberAccessExpressionSyntax member)
            {
                return;
            }

            expression = member.Expression;
        }
    }

    private static bool ReturnsNothing(ArrowExpressionClauseSyntax body)
    {
        TypeSyntax? returns = body.Parent switch
        {
            MethodDeclarationSyntax method => method.ReturnType,
            LocalFunctionStatementSyntax function => function.ReturnType,
            _ => null,
        };
        return returns is PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword };
    }

    // The call a chain starts from: Button for Button("Sort", m).Id(3).
    private static string? MadeBy(SyntaxNodeAnalysisContext context, InvocationExpressionSyntax chain)
    {
        InvocationExpressionSyntax root = Root(chain);
        return context.SemanticModel.GetSymbolInfo(root, context.CancellationToken).Symbol is IMethodSymbol call
            ? call.Name
            : null;
    }

    // What Within(...) or ui.Open(...) opens; the expression itself when it isn't one.
    private static ExpressionSyntax Opened(ExpressionSyntax used) =>
        OpenedCall(used) is { } argument ? argument : used;

    private static ExpressionSyntax? OpenedCall(ExpressionSyntax used) => used switch
    {
        InvocationExpressionSyntax
        {
            Expression: IdentifierNameSyntax { Identifier.ValueText: "Open" or "Within" }
                or MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Open" or "Within" },
            ArgumentList.Arguments.Count: 1,
        } open => open.ArgumentList.Arguments[0].Expression,
        _ => null,
    };

    private static bool Opens(IMethodSymbol method) =>
        (method.ReducedFrom ?? method).GetAttributes()
            .Any(attribute => attribute.AttributeClass is
            {
                Name: "OpensAttribute",
                ContainingNamespace.Name: "CushtyUI",
            });

    // CUSHTY005: using (Within(Box()...OnClick(m))) Icon(...); with no Label or Tooltip.
    private static void Using(SyntaxNodeAnalysisContext context, Types types)
    {
        var usingStatement = (UsingStatementSyntax)context.Node;
        if (usingStatement.Expression is not { } expression
            || Opened(expression) is not InvocationExpressionSyntax opened)
        {
            return;
        }

        // using (Row(onClick: m)), a container that opens as it's made, or using (Within(Box().OnClick(m))).
        InvocationExpressionSyntax root = Root(opened);
        bool clicks = Named(root, "OnClick") || Chain(opened).Any(name => name == "OnClick");
        bool named = Named(root, "Label", "Tooltip") || Chain(opened).Any(name => name is "Label" or "Tooltip");
        if (!clicks || named)
        {
            return;
        }

        StatementSyntax[] body = usingStatement.Statement is BlockSyntax block
            ? [.. block.Statements]
            : [usingStatement.Statement];
        if (body.Length == 0)
        {
            return;
        }

        foreach (StatementSyntax statement in body)
        {
            if (statement is not ExpressionStatementSyntax { Expression: InvocationExpressionSyntax invocation })
            {
                return;
            }

            ISymbol? symbol = context.SemanticModel.GetSymbolInfo(Root(invocation), context.CancellationToken).Symbol;
            if (symbol is not IMethodSymbol made || !types.IsUi(made.ContainingType) || made.Name != "Icon")
            {
                return;
            }
        }

        Location location = usingStatement.Expression.GetLocation();
        context.ReportDiagnostic(Diagnostic.Create(UnnamedIconButton, location, "This clickable element"));
    }

    // "Row" or "Column" for the element whose using block this call is in, if its chain says which
    // (it starts with ui.Row() or ui.Column() and doesn't set Direction), else null.
    private static string? ParentAxis(SyntaxNode call)
    {
        for (SyntaxNode? node = call.Parent; node != null; node = node.Parent)
        {
            if (node is MemberDeclarationSyntax)
            {
                return null;
            }

            if (node is not UsingStatementSyntax { Expression: { } used } usingStatement
                || used.Span.Contains(call.Span))
            {
                continue;
            }

            string[] chain = [.. Chain(Opened(used))];
            if (chain.Contains("Direction") || chain.Length == 0)
            {
                return null;
            }

            string first = chain[chain.Length - 1];
            return first is "Row" or "Column" ? first : null;
        }

        return null;
    }

    // The loop the element is made in, if no using of another element is closer: under a parent made
    // in the loop, the parent is the one that needs the id.
    private static StatementSyntax? LoopAround(InvocationExpressionSyntax call)
    {
        for (SyntaxNode? node = call.Parent; node != null; node = node.Parent)
        {
            switch (node)
            {
                case UsingStatementSyntax usingStatement
                    when usingStatement.Expression == null || !usingStatement.Expression.Span.Contains(call.Span):
                    return null;
                case ForStatementSyntax or ForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax:
                    return (StatementSyntax)node;
                case MemberDeclarationSyntax or LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax:
                    return null;
            }
        }

        return null;
    }

    private static bool HasId(InvocationExpressionSyntax made, StatementSyntax loop, SemanticModel model)
    {
        if (ChainHas(made, "Id"))
        {
            return true;
        }

        // Element<T> e = ui.Text(...); ... e.Id(...): the id goes on the local later in the loop.
        SyntaxNode top = Top(made);
        ISymbol? local = top.Parent switch
        {
            EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax variable } => model.GetDeclaredSymbol(variable),
            AssignmentExpressionSyntax assignment when assignment.Right == top =>
                model.GetSymbolInfo(assignment.Left).Symbol,
            _ => null,
        };
        if (local == null)
        {
            return top.Parent is ArgumentSyntax; // passed to a method: it may give it an id
        }

        return loop.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(invocation =>
            invocation.Expression is MemberAccessExpressionSyntax
            {
                Name.Identifier.ValueText: "Id",
                Expression: IdentifierNameSyntax id,
            }
            && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(id).Symbol, local));
    }

    // The outermost call of the fluent chain an invocation starts: ui.Text(x).Id(1).Bold() for ui.Text(x).
    private static SyntaxNode Top(ExpressionSyntax expression)
    {
        SyntaxNode node = expression;
        while (node.Parent is MemberAccessExpressionSyntax access
            && access.Expression == node
            && access.Parent is InvocationExpressionSyntax invocation)
        {
            node = invocation;
        }

        return node;
    }

    // A call in the chain, or a named argument of the call that made it: .Id(i) or id: i.
    private static bool ChainHas(InvocationExpressionSyntax made, params string[] names)
    {
        if (Named(made, names))
        {
            return true;
        }

        SyntaxNode node = made;
        while (node.Parent is MemberAccessExpressionSyntax access
            && access.Expression == node
            && access.Parent is InvocationExpressionSyntax invocation)
        {
            if (names.Contains(access.Name.Identifier.ValueText))
            {
                return true;
            }

            node = invocation;
        }

        return false;
    }

    // ui.Row(id: i) for Id: an argument named for the setting, the call's name with a small first letter.
    private static bool Named(InvocationExpressionSyntax call, params string[] names) =>
        call.ArgumentList.Arguments.Any(argument => argument.NameColon is { } colon
            && names.Any(name =>
                colon.Name.Identifier.ValueText == char.ToLowerInvariant(name[0]) + name.Substring(1)));

    // The method names of a chain read back from its end: ui.Box().OnClick(m).Id(1) → Id, OnClick, Box.
    // The names of a chain's calls, last first: Gap, Row for Row().Gap(8) or ui.Row().Gap(8).
    private static System.Collections.Generic.IEnumerable<string> Chain(ExpressionSyntax expression)
    {
        while (expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access })
        {
            yield return access.Name.Identifier.ValueText;
            expression = access.Expression;
        }

        if (expression is InvocationExpressionSyntax { Expression: IdentifierNameSyntax bare })
        {
            yield return bare.Identifier.ValueText;
        }
    }

    // The first call of a chain: ui.Icon(p) in ui.Icon(p).Size(16).Id(1).
    internal static InvocationExpressionSyntax Root(InvocationExpressionSyntax invocation)
    {
        while (invocation.Expression is MemberAccessExpressionSyntax { Expression: InvocationExpressionSyntax inner })
        {
            invocation = inner;
        }

        return invocation;
    }

    // CUSHTY011: a page's field, property, event or nested type with the name of one of its bare calls, a TableState
    // called Table. In the page the name finds the member before the inherited call, so Table(...) is an error
    // somewhere else (a non-invocable member, a missing overload) rather than at the name that caused it.
    private static void HidesCall(SymbolAnalysisContext context, Types types)
    {
        var page = (INamedTypeSymbol)context.Symbol;
        if (!IsPage(page, types))
        {
            return;
        }

        foreach (ISymbol member in page.GetMembers())
        {
            if (member.IsImplicitlyDeclared || member.IsOverride || member.Locations.Length == 0)
            {
                continue;
            }

            string? kind = member switch
            {
                IFieldSymbol => "field",
                IPropertySymbol => "property",
                IEventSymbol => "event",
                INamedTypeSymbol => "type",
                _ => null,
            };
            if (kind != null && IsInheritedCall(page.BaseType, member.Name, types))
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(MemberHidesCall, member.Locations[0], member.Name, kind));
            }
        }
    }

    // CUSHTY013: a page's [Command] method with a UiContext parameter. The page's bare calls reach the window the
    // command runs for, as a render's do, so the parameter is a second way to write the same thing.
    private static void TakesContext(
        SymbolAnalysisContext context, Types types, INamedTypeSymbol command, INamedTypeSymbol uiContext)
    {
        var method = (IMethodSymbol)context.Symbol;
        if (method.ContainingType is not { } page || !IsPage(page, types))
        {
            return;
        }

        bool isCommand = method.GetAttributes()
            .Any(attribute => SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, command));
        if (!isCommand)
        {
            return;
        }

        foreach (IParameterSymbol parameter in method.Parameters)
        {
            if (SymbolEqualityComparer.Default.Equals(parameter.Type, uiContext) && parameter.Locations.Length > 0)
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(CommandTakesContext, parameter.Locations[0], method.Name));
            }
        }
    }

    // CUSHTY014: a page's constructor calling an async method of its own or anything else that hands back a task to
    // await (not Task.Run or Task.Delay, which say where they run). Nothing awaits it there, and the await inside it
    // carries on on the thread pool, as the page has no context of its own until its window opens.
    private static void StartedInConstructor(OperationAnalysisContext context, Types types)
    {
        if (context.ContainingSymbol is not IMethodSymbol { MethodKind: MethodKind.Constructor } constructor
            || !IsPage(constructor.ContainingType, types))
        {
            return;
        }

        IMethodSymbol called = ((IInvocationOperation)context.Operation).TargetMethod;
        bool async = called.IsAsync || IsAwaitable(called.ReturnType);
        if (async && called.ContainingType?.ToDisplayString() is not ("System.Threading.Tasks.Task"
            or "System.Threading.Tasks.ValueTask"))
        {
            context.ReportDiagnostic(
                Diagnostic.Create(WorkInConstructor, context.Operation.Syntax.GetLocation(), called.Name));
        }
    }

    // CUSHTY016: two of CushtyUI's Content(...) calls that both run in one pass of a method. A window has one content,
    // its main landmark and the source of its title; a second in another view's render is the check rule
    // two-content's to find. A method may make one of two by state (an if and its else, two cases of a switch, the
    // sides of a ?:, one before an early return), so a call is found only where the method's flow graph says it runs
    // with another surely: after one that runs on every path to it, before one that runs on every path from it, or
    // in a loop, which runs it again. Two that may both run on some path, by conditions the graph can't weigh, are
    // left to the check rule. One in a lambda or local function is in another graph and left too.
    private static void TwoContents(OperationAnalysisContext context, Types types)
    {
        var body = (IMethodBodyOperation)context.Operation;
        if (!body.Descendants().Any(operation => IsContent(operation, types)))
        {
            return;
        }

        var graph = ControlFlowGraph.Create(body, context.CancellationToken);
        var calls = new System.Collections.Generic.List<(int Block, int Position, SyntaxNode Syntax)>();
        foreach (BasicBlock block in graph.Blocks)
        {
            System.Collections.Generic.IEnumerable<IOperation> operations = block.BranchValue is { } branch
                ? block.Operations.Append(branch)
                : block.Operations;
            foreach (IOperation operation in operations)
            {
                foreach (IOperation call in operation.DescendantsAndSelf().Where(each => IsContent(each, types)))
                {
                    calls.Add((block.Ordinal, call.Syntax.SpanStart, call.Syntax));
                }
            }
        }

        const int Entry = 0, Nowhere = -1;
        int exit = graph.Blocks.Length - 1;
        foreach ((int block, int position, SyntaxNode syntax) in calls)
        {
            bool second = Reaches(graph, block, block, Nowhere);
            foreach ((int otherBlock, int otherPosition, _) in calls)
            {
                if (second)
                {
                    break;
                }

                if (otherBlock == block)
                {
                    second = otherPosition < position;
                }
                else if (Reaches(graph, Entry, otherBlock, Nowhere) && Reaches(graph, Entry, block, Nowhere))
                {
                    // The other on every path to this one, or this one on every path on from the other.
                    bool otherRanFirst = !Reaches(graph, Entry, block, avoid: otherBlock);
                    bool runsAfterOther = !Reaches(graph, otherBlock, exit, avoid: block);
                    second = otherRanFirst || runsAfterOther;
                }
            }

            if (second)
            {
                context.ReportDiagnostic(Diagnostic.Create(SecondContent, syntax.GetLocation()));
            }
        }
    }

    private static bool IsContent(IOperation operation, Types types) =>
        operation is IInvocationOperation { TargetMethod: { Name: "Content", ContainingType: { } owner } }
        && types.IsUi(owner);

    // Whether a path in the flow graph goes on from block from to block to without passing through block avoid. A
    // branch with no destination (a throw, the end of a finally) leaves the method: it reaches the exit block, the
    // graph's last.
    private static bool Reaches(ControlFlowGraph graph, int from, int to, int avoid)
    {
        int exit = graph.Blocks.Length - 1;
        bool[] seen = new bool[graph.Blocks.Length];
        var pending = new System.Collections.Generic.Stack<int>();
        Next(graph.Blocks[from]);
        while (pending.Count > 0)
        {
            int block = pending.Pop();
            if (block == avoid || seen[block])
            {
                continue;
            }

            if (block == to)
            {
                return true;
            }

            seen[block] = true;
            Next(graph.Blocks[block]);
        }

        return false;

        void Next(BasicBlock block)
        {
            if (block.ConditionalSuccessor is { } conditional)
            {
                pending.Push(conditional.Destination?.Ordinal ?? exit);
            }

            if (block.FallThroughSuccessor is { } fallThrough)
            {
                pending.Push(fallThrough.Destination?.Ordinal ?? exit);
            }
        }
    }

    // CUSHTY015: waiting on a task, task.Result, task.Wait(), task.GetAwaiter().GetResult() or Task.WaitAll, anywhere
    // in an app, as a page's command reaches a helper class's code too (an app's trust command hung in a file write
    // its signer store waited on). The app thread is its synchronisation context, so an await in the task waits for
    // the thread the wait holds. Left alone: Main and top-level statements, before the window has an app thread; a
    // wait in a lambda or local function (Run's work, on the thread pool); one on Task.Run(...), whose work starts on
    // the thread pool; and one on a task the method awaited or checked IsCompleted on before, as after
    // await Task.WhenAll(first, second).
    private static void Waits(OperationAnalysisContext context)
    {
        if (context.ContainingSymbol is IMethodSymbol { Name: "Main" or "<Main>$", IsStatic: true })
        {
            return;
        }

        IOperation operation = context.Operation;
        IOperation? task = operation switch
        {
            IPropertyReferenceOperation { Property.Name: "Result", Instance: { } instance }
                when IsAwaitable(instance.Type) => instance,
            IInvocationOperation { TargetMethod.Name: "Wait", Instance: { } instance }
                when IsAwaitable(instance.Type) => instance,
            IInvocationOperation
            {
                TargetMethod.Name: "GetResult",
                Instance: IInvocationOperation { TargetMethod.Name: "GetAwaiter", Instance: { } instance },
            } when IsAwaitable(instance.Type) => instance,
            IInvocationOperation { TargetMethod: { Name: "WaitAll" or "WaitAny", IsStatic: true } method }
                when method.ContainingType?.ToDisplayString() == "System.Threading.Tasks.Task" => operation,
            _ => null,
        };
        if (task == null || InLambda(operation) || IsTaskRun(Unwrap(task)))
        {
            return;
        }

        ISymbol? waited = Referenced(Unwrap(task));
        if (waited != null && (FinishedBefore(operation, waited) || HoldsTaskRun(operation, waited)))
        {
            return;
        }

        context.ReportDiagnostic(
            Diagnostic.Create(WaitsOnTask, operation.Syntax.GetLocation(), operation.Syntax.ToString()));
    }

    private static bool IsTaskRun(IOperation task) =>
        task is IInvocationOperation { TargetMethod: { Name: "Run", IsStatic: true } run }
            && run.ContainingType?.ToDisplayString() == "System.Threading.Tasks.Task";

    // Whether the task is a local made by Task.Run: Task writing = Task.Run(...); then writing.Wait(timeout).
    private static bool HoldsTaskRun(IOperation wait, ISymbol task) =>
        task is ILocalSymbol
            && Root(wait).Descendants().Any(operation => operation is IVariableDeclaratorOperation declarator
                && SymbolEqualityComparer.Default.Equals(declarator.Symbol, task)
                && declarator.Initializer?.Value is { } value
                && IsTaskRun(Unwrap(value)));

    private static IOperation Root(IOperation operation)
    {
        while (operation.Parent != null)
        {
            operation = operation.Parent;
        }

        return operation;
    }

    private static bool InLambda(IOperation operation)
    {
        for (IOperation? at = operation.Parent; at != null; at = at.Parent)
        {
            if (at is IAnonymousFunctionOperation or ILocalFunctionOperation)
            {
                return true;
            }
        }

        return false;
    }

    private static ISymbol? Referenced(IOperation operation) => operation switch
    {
        ILocalReferenceOperation local => local.Local,
        IFieldReferenceOperation field => field.Field,
        IParameterReferenceOperation parameter => parameter.Parameter,
        IPropertyReferenceOperation property => property.Property,
        _ => null,
    };

    // Whether the method awaits the task, alone or among others, or reads its IsCompleted, before the wait.
    private static bool FinishedBefore(IOperation wait, ISymbol task)
    {
        int at = wait.Syntax.SpanStart;
        foreach (IOperation operation in Root(wait).Descendants())
        {
            if (operation.Syntax.SpanStart >= at)
            {
                continue;
            }

            bool finished = operation switch
            {
                IAwaitOperation awaited => Mentions(awaited.Operation, task),
                IPropertyReferenceOperation { Property.Name: "IsCompleted" or "IsCompletedSuccessfully" } done =>
                    done.Instance != null && Mentions(done.Instance, task),
                _ => false,
            };
            if (finished)
            {
                return true;
            }
        }

        return false;
    }

    private static bool Mentions(IOperation operation, ISymbol symbol) =>
        SymbolEqualityComparer.Default.Equals(Referenced(Unwrap(operation)), symbol)
            || operation.Descendants().Any(inner => SymbolEqualityComparer.Default.Equals(Referenced(inner), symbol));

    private static bool IsAwaitable(ITypeSymbol? type) =>
        type is INamedTypeSymbol { Name: "Task" or "ValueTask" } named
            && named.ContainingNamespace?.ToDisplayString() == "System.Threading.Tasks";

    // A page: a class deriving from one of CushtyUI's page classes (UiApp, UiView, App, View).
    private static bool IsPage(INamedTypeSymbol type, Types types)
    {
        for (INamedTypeSymbol? baseType = type.BaseType; baseType != null; baseType = baseType.BaseType)
        {
            if (types.IsUi(baseType))
            {
                return true;
            }
        }

        return false;
    }

    // Whether one of CushtyUI's page classes above the page has a method by that name the page can call bare.
    private static bool IsInheritedCall(INamedTypeSymbol? baseType, string name, Types types)
    {
        for (; baseType != null; baseType = baseType.BaseType)
        {
            if (!types.IsUi(baseType))
            {
                continue;
            }

            foreach (ISymbol member in baseType.GetMembers(name))
            {
                if (member is IMethodSymbol { MethodKind: MethodKind.Ordinary } method
                    && method.DeclaredAccessibility is Accessibility.Public or Accessibility.Protected
                        or Accessibility.ProtectedOrInternal)
                {
                    return true;
                }
            }
        }

        return false;
    }

    // CUSHTY012: Element<M> list = ListBox(); or list = Row(); a container kept in an Element local. The conversion
    // compiles, but the local can't go in the using that closes it and has lost RowsOnScreen and Below. Passing one
    // where an element is asked for, or returning one whose using has closed, is what the conversion is for.
    private static void KeptAsElement(OperationAnalysisContext context, Types types)
    {
        var conversion = (IConversionOperation)context.Operation;
        if (!conversion.IsImplicit
            || conversion.OperatorMethod == null
            || !types.IsContainer(conversion.Operand.Type)
            || types.IsContainer(conversion.Type)
            || !types.IsElement(conversion.Type))
        {
            return;
        }

        string? local = conversion.Parent switch
        {
            IVariableInitializerOperation { Parent: IVariableDeclaratorOperation declarator } =>
                declarator.Symbol.Name,
            ISimpleAssignmentOperation { Target: ILocalReferenceOperation target } assignment
                when assignment.Value == conversion => target.Local.Name,
            _ => null,
        };
        if (local != null)
        {
            context.ReportDiagnostic(Diagnostic.Create(ContainerAsElement, conversion.Syntax.GetLocation(), local));
        }
    }

    // [SetsId]: the call keys what it makes.
    private static bool SetsId(IMethodSymbol method) =>
        method.GetAttributes()
            .Any(attribute => attribute.AttributeClass is
            {
                Name: "SetsIdAttribute",
                ContainingNamespace.Name: "CushtyUI",
            });

    private static IOperation Unwrap(IOperation value)
    {
        while (value is IConversionOperation conversion)
        {
            value = conversion.Operand;
        }

        return value;
    }

    private static bool OneOrLess(IOperation value)
    {
        value = Unwrap(value);
        if (value is IInvocationOperation { TargetMethod.Name: "Px", Arguments.Length: 1 } px)
        {
            return OneOrLess(px.Arguments[0].Value);
        }

        return value.ConstantValue is { HasValue: true, Value: var constant }
            && constant is int or float or double
            && System.Convert.ToDouble(constant) is >= 0 and <= 1;
    }

    private static string Text(IOperation value) => value.Syntax.ToString();
}
