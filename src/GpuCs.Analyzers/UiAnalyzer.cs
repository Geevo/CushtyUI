using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace GpuCs.Analyzers;

/// <summary>
/// Mistakes in code that describes a gpu-cs UI, found as it is typed. Each was made in the Gallery and found by a
/// person looking, by the headless check at run time, or by an allocation test, and each message says the fix in
/// gpu-cs's own calls.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class UiAnalyzer : DiagnosticAnalyzer
{
    private const string Category = "GpuCs";
    private const string Help = "https://gpu-cs/docs/analyzers#";

    public static readonly DiagnosticDescriptor StringEachRender = new(
        "GPUCS001", "A string built every render",
        "{0} builds a new string every time the UI is described, which is every frame something moves; {1}",
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true, helpLinkUri: Help + "GPUCS001");

    public static readonly DiagnosticDescriptor LiteralColour = new(
        "GPUCS002", "A colour that isn't the theme's",
        "{0} is the same colour in light and dark and doesn't follow the accent; use the theme's (ui.Theme.Accent, Text, MutedText, Surface, Border, Error and the rest), or ColorF.ReadableOn(background) for a colour of your own that must read, or keep it in a named field if it is data (a chart series, a label's colour)",
        Category, DiagnosticSeverity.Info, isEnabledByDefault: true, helpLinkUri: Help + "GPUCS002");

    public static readonly DiagnosticDescriptor GrowFromOne = new(
        "GPUCS003", "Use Share() to split a row evenly",
        "{0}: a fixed size that grows is a way to split a line by weight alone, whatever the content; Share() says so, and Share(2) takes twice the room",
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true, helpLinkUri: Help + "GPUCS003");

    public static readonly DiagnosticDescriptor NoKeyInLoop = new(
        "GPUCS004", "An element made in a loop without a key",
        "ui.{0} is made in a loop with no Key(): when an item is added, removed or moved the rest take its state (focus, hover, typed text, motion) by place; add .Key(...) with something that names the item, its id or index",
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true, helpLinkUri: Help + "GPUCS004");

    public static readonly DiagnosticDescriptor UnnamedIconButton = new(
        "GPUCS005", "A button with only an icon and no name",
        "{0} shows only an icon, so a screen reader has nothing to say for it and a person nothing to read on hover; add .Label(\"...\") and .Tooltip(\"...\") with what it does",
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true, helpLinkUri: Help + "GPUCS005");

    public static readonly DiagnosticDescriptor LambdaEachRender = new(
        "GPUCS007", "A lambda that allocates every render",
        "{0}",
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true, helpLinkUri: Help + "GPUCS007");

    public static readonly DiagnosticDescriptor UsingDoesntOpen = new(
        "GPUCS008", "A using round an element that doesn't open",
        "ui.{0} doesn't open, so what's in this using goes in its parent and the parent is left open; make it ui.Row or ui.Column, which open as they're made, or take the using away",
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true, helpLinkUri: Help + "GPUCS008");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(StringEachRender, LiteralColour, GrowFromOne, NoKeyInLoop, UnnamedIconButton,
            LambdaEachRender, UsingDoesntOpen);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            INamedTypeSymbol? ui = start.Compilation.GetTypeByMetadataName("GpuCs.UI.Ui`1");
            INamedTypeSymbol? element = start.Compilation.GetTypeByMetadataName("GpuCs.UI.Element`1");
            INamedTypeSymbol? color = start.Compilation.GetTypeByMetadataName("GpuCs.ColorF");
            if (ui == null || element == null) return; // not a gpu-cs app
            var types = new Types(ui, element, color);
            start.RegisterOperationAction(c => InterpolatedString(c, types), OperationKind.InterpolatedString);
            start.RegisterOperationAction(c => Invocation(c, types), OperationKind.Invocation);
            start.RegisterOperationAction(c => Concatenation(c, types), OperationKind.Binary);
            if (color != null) start.RegisterOperationAction(c => Colour(c, types), OperationKind.ObjectCreation, OperationKind.Invocation);
            start.RegisterSyntaxNodeAction(c => Using(c, types), SyntaxKind.UsingStatement);
            start.RegisterSyntaxNodeAction(c => UsingDeclaration(c, types), SyntaxKind.LocalDeclarationStatement);
            start.RegisterOperationAction(c => Lambda(c, types), OperationKind.AnonymousFunction);
        });
    }

    private sealed class Types(INamedTypeSymbol ui, INamedTypeSymbol element, INamedTypeSymbol? color)
    {
        public bool IsUi(ITypeSymbol? t) => SymbolEqualityComparer.Default.Equals(t?.OriginalDefinition, ui);
        public bool IsElement(ITypeSymbol? t) => SymbolEqualityComparer.Default.Equals(t?.OriginalDefinition, element);
        public bool IsColour(ITypeSymbol? t) => color != null && SymbolEqualityComparer.Default.Equals(t, color);
        public bool IsUiCall(IMethodSymbol m) => IsUi(m.ContainingType) || IsElement(m.ContainingType);
    }

    // GPUCS001: $"..." that becomes a string, passed to the UI. Straight into ui.Text it binds to the handler, which
    // formats into the frame's buffer; in a ?: or ?? it is a string first.
    private static void InterpolatedString(OperationAnalysisContext c, Types types)
    {
        var op = (IInterpolatedStringOperation)c.Operation;
        HolesMakingStrings(c, types, op);
        if (op.ConstantValue.HasValue || op.Type?.SpecialType != SpecialType.System_String) return;
        IOperation? at = op.Parent;
        bool branch = false;
        while (at is IConversionOperation or IConditionalOperation or ICoalesceOperation or IParenthesizedOperation)
        {
            if (at is IConditionalOperation or ICoalesceOperation) branch = true;
            at = at.Parent;
        }
        if (at is not IArgumentOperation { Parent: IInvocationOperation call } arg || !types.IsUiCall(call.TargetMethod)) return;
        string name = call.TargetMethod.Name;
        bool span = TakesSpan(call.TargetMethod, arg.Parameter);
        string how = name is "Text" or "Span" && branch
            ? $"ui.{name}($\"...\") formats with nothing allocated only when the $\"...\" is its whole argument, so call ui.{name} in each branch: if (...) ui.{name}(\"...\"); else ui.{name}($\"...\");"
            : span ? $"ui.Format($\"...\") formats into the render's own text with nothing allocated: {name}(..., ui.Format($\"...\"))"
            : $"{name} keeps a string, so make it once: a field set when the value changes, or a static array for a fixed set ({name}(Names[i]))";
        c.ReportDiagnostic(Diagnostic.Create(StringEachRender, op.Syntax.GetLocation(), $"$\"...\" passed to {name}", how));
    }

    // The parameter is a span, or the method has an overload taking a span there (Label(string) and Label(span)).
    private static bool TakesSpan(IMethodSymbol method, IParameterSymbol? parameter)
    {
        if (parameter is null) return false;
        if (parameter.Type is INamedTypeSymbol { Name: "ReadOnlySpan" }) return true;
        foreach (ISymbol m in method.ContainingType.GetMembers(method.Name))
            if (m is IMethodSymbol o && o.Parameters.Length == method.Parameters.Length
                && o.Parameters[parameter.Ordinal].Type is INamedTypeSymbol { Name: "ReadOnlySpan" }) return true;
        return false;
    }

    // GPUCS001 too: "Total: " + n passed to the UI is a new string each render, as $"..." into a string is; the
    // $"..." the call takes as its whole argument is formatted into the render's own text instead.
    private static void Concatenation(OperationAnalysisContext c, Types types)
    {
        var op = (IBinaryOperation)c.Operation;
        if (op.OperatorKind != BinaryOperatorKind.Add || op.Type?.SpecialType != SpecialType.System_String || op.ConstantValue.HasValue) return;
        IOperation? at = op.Parent;
        bool branch = false;
        while (at is IConversionOperation or IConditionalOperation or ICoalesceOperation or IParenthesizedOperation)
        {
            if (at is IConditionalOperation or ICoalesceOperation) branch = true;
            at = at.Parent;
        }
        if (at is not IArgumentOperation { Parent: IInvocationOperation call } arg || !types.IsUiCall(call.TargetMethod)) return;
        string name = call.TargetMethod.Name;
        bool span = TakesSpan(call.TargetMethod, arg.Parameter);
        string how = name is "Text" or "Span" && !branch
            ? $"write it as one $\"...\" with the values in holes, ui.{name}($\"Total: {{n}}\"), and it is formatted into the render's own text"
            : span ? $"write it as ui.Format($\"...\") with the values in holes: {name}(..., ui.Format($\"Total: {{n}}\"))"
            : $"{name} keeps a string, so make it once: a field set when the value changes";
        c.ReportDiagnostic(Diagnostic.Create(StringEachRender, op.Syntax.GetLocation(), $"{op.Syntax} passed to {name}", how));
    }

    // GPUCS001 too: {x.ToString(...)} in a hole of a $"..." the UI formats itself makes the string the handler is
    // there to avoid; the hole takes the format after a colon, and a culture goes first: ui.Text(culture, $"{x:N1}").
    private static void HolesMakingStrings(OperationAnalysisContext c, Types types, IInterpolatedStringOperation op)
    {
        IOperation? at = op.Parent;
        while (at is IConversionOperation or IParenthesizedOperation or IInterpolatedStringHandlerCreationOperation) at = at.Parent;
        if (at is not IArgumentOperation { Parent: IInvocationOperation call } || !types.IsUiCall(call.TargetMethod)) return;
        foreach (IInterpolatedStringContentOperation part in op.Parts)
        {
            IOperation? hole = part switch
            {
                IInterpolationOperation i => i.Expression,
                IInterpolatedStringAppendOperation { AppendCall: IInvocationOperation append } when append.Arguments.Length > 0 => append.Arguments[0].Value,
                _ => null,
            };
            while (hole is IConversionOperation conv) hole = conv.Operand;
            if (hole is not IInvocationOperation { TargetMethod.Name: "ToString" } made || made.Instance == null) continue;
            string how = made.Arguments.Length == 0
                ? "put the value itself in the hole, {value}, and it is formatted into the render's own text"
                : "put the value in the hole with its format after a colon, {value:format}, and a culture first, ui.Text(culture, $\"...\"), and it is formatted into the render's own text";
            c.ReportDiagnostic(Diagnostic.Create(StringEachRender, made.Syntax.GetLocation(), $"{made.Syntax} in $\"...\" passed to {call.TargetMethod.Name}", how));
        }
    }

    private static void Invocation(OperationAnalysisContext c, Types types)
    {
        var call = (IInvocationOperation)c.Operation;
        IMethodSymbol m = call.TargetMethod;
        if (!types.IsUiCall(m)) return;

        // GPUCS003: Width(1).Grow() or Grow().Width(1), and Height alike.
        if (m.Name is "Grow" or "Width" or "Height" && call.Instance is IInvocationOperation inner && types.IsElement(inner.TargetMethod.ContainingType))
        {
            IInvocationOperation? size = m.Name == "Grow" ? inner : inner.TargetMethod.Name == "Grow" ? call : null;
            IInvocationOperation? grow = m.Name == "Grow" ? call : inner.TargetMethod.Name == "Grow" ? inner : null;
            if (size != null && grow != null && size.TargetMethod.Name is "Width" or "Height" && size != grow
                && size.Arguments.Length == 1 && OneOrLess(size.Arguments[0].Value)
                && ParentAxis(call.Syntax) is var axis && (size.TargetMethod.Name == "Width" ? axis != "Column" : axis == "Column"))
                c.ReportDiagnostic(Diagnostic.Create(GrowFromOne, call.Syntax.GetLocation(), $"{size.TargetMethod.Name}({Text(size.Arguments[0].Value)}).Grow()"));
        }

        // GPUCS004: an element made on ui in a loop, with no key in its chain or on the local it is kept in.
        if (types.IsUi(m.ContainingType) && types.IsElement(m.ReturnType) && !Keyed(m) && call.Syntax is InvocationExpressionSyntax syntax
            && LoopAround(syntax) is { } loop && !HasKey(syntax, loop, c.Operation.SemanticModel!))
            c.ReportDiagnostic(Diagnostic.Create(NoKeyInLoop, syntax.GetLocation(), m.Name));

        // GPUCS005: ui.Button(click, "") with no name in its chain.
        if (types.IsUi(m.ContainingType) && m.Name == "Button" && call.Syntax is InvocationExpressionSyntax button
            && call.Arguments.FirstOrDefault(a => a.Parameter?.Name == "label") is { } label
            && Unwrap(label.Value).ConstantValue is { HasValue: true, Value: "" } && !ChainHas(button, "Label", "Tooltip"))
            c.ReportDiagnostic(Diagnostic.Create(UnnamedIconButton, button.GetLocation(), "This button"));
    }

    // GPUCS002: ColorF made from literals, passed straight to an element.
    private static void Colour(OperationAnalysisContext c, Types types)
    {
        IOperation op = c.Operation;
        bool literal = op switch
        {
            IObjectCreationOperation o => types.IsColour(o.Type) && o.Arguments.All(a => a.Value.ConstantValue.HasValue || a.ArgumentKind == ArgumentKind.DefaultValue),
            IInvocationOperation i => types.IsColour(i.TargetMethod.ContainingType) && i.TargetMethod.IsStatic && i.TargetMethod.Name is "FromRgb" or "Hex"
                && i.Arguments.All(a => a.Value.ConstantValue.HasValue || a.ArgumentKind == ArgumentKind.DefaultValue || a.Value is IConversionOperation { Operand.ConstantValue.HasValue: true }),
            _ => false,
        };
        if (!literal) return;
        IOperation? at = op.Parent;
        while (at is IConversionOperation or IParenthesizedOperation) at = at.Parent;
        // A shadow is a darkening, the same in either theme.
        if (at is IArgumentOperation { Parent: IInvocationOperation call } && types.IsElement(call.TargetMethod.ContainingType)
            && !call.TargetMethod.Name.StartsWith("Shadow", System.StringComparison.Ordinal))
            c.ReportDiagnostic(Diagnostic.Create(LiteralColour, op.Syntax.GetLocation(), op.Syntax.ToString()));
    }

    // GPUCS007: a lambda in a method that describes UI (one taking a Ui) that captures something. Capturing a local
    // or parameter, C# makes the closure where that variable's scope starts, so every render pays for it whether or
    // not the lambda's line runs (an app's composer, 24 B a render it didn't change); capturing only this,
    // a new delegate each time the line runs (List.Find(x => x.Id == _id) in a shell, 936 B a render).
    private static void Lambda(OperationAnalysisContext c, Types types)
    {
        var op = (IAnonymousFunctionOperation)c.Operation;
        if (op.Symbol.IsStatic) return;
        IMethodSymbol? method = c.ContainingSymbol as IMethodSymbol;
        while (method is { MethodKind: MethodKind.LocalFunction or MethodKind.AnonymousFunction }) method = method.ContainingSymbol as IMethodSymbol;
        if (method == null || !method.Parameters.Any(p => types.IsUi(p.Type))) return;
        // Only the outermost lambda: one inside it is made when it runs, not when the method does.
        for (IOperation? at = op.Parent; at != null; at = at.Parent)
            if (at is IAnonymousFunctionOperation or ILocalFunctionOperation) return;
        DataFlowAnalysis? flow = op.SemanticModel!.AnalyzeDataFlow(op.Syntax);
        if (flow == null || !flow.Succeeded) return;
        var captured = flow.CapturedInside.Where(v => !v.Locations.Any(l => op.Syntax.Span.Contains(l.SourceSpan))).ToList();
        bool usesThis = flow.ReadInside.Any(v => v is IParameterSymbol { IsThis: true })
            || op.Body.Descendants().Any(o => o is IInstanceReferenceOperation);
        captured.RemoveAll(v => v is IParameterSymbol { IsThis: true });
        string where = method.Name;
        string message;
        if (captured.Count > 0)
        {
            string names = string.Join(", ", captured.Select(v => v.Name));
            message = $"This lambda uses {names} from {where}, so C# makes a closure for it where {(captured.Count == 1 ? "that variable's" : "those variables'")} scope starts, every render, whether or not this line runs; "
                + "use a loop instead of a call taking a lambda (Find, Any, Where), or move the code that makes the lambda into a method of its own so the closure is made only when it's called";
        }
        else if (usesThis)
            message = $"This lambda uses the page, so each time this line runs in {where} it makes a new delegate; "
                + "use a loop instead of a call taking a lambda (Find, Any, Where), a [Command] method for a click, or a delegate made once in a field";
        else return; // captures nothing: C# makes it once and keeps it
        c.ReportDiagnostic(Diagnostic.Create(LambdaEachRender, op.Syntax.GetLocation(), message));
    }

    // GPUCS008: using var row = ui.Box(...); as the using statement below.
    private static void UsingDeclaration(SyntaxNodeAnalysisContext c, Types types)
    {
        var d = (LocalDeclarationStatementSyntax)c.Node;
        if (d.UsingKeyword == default) return;
        foreach (VariableDeclaratorSyntax v in d.Declaration.Variables)
            if (v.Initializer?.Value is InvocationExpressionSyntax used) NotOpened(c, types, used);
    }

    // GPUCS008: using (ui.Box(...)) { ... }. Element is IDisposable so the using compiles, but a Box (any call not
    // marked [Opens]) was never opened: its children go in its parent and the run-time error names the parent.
    private static void NotOpened(SyntaxNodeAnalysisContext c, Types types, InvocationExpressionSyntax element)
    {
        if (!types.IsElement(c.SemanticModel.GetTypeInfo(element, c.CancellationToken).Type)) return;
        IMethodSymbol? root = null;
        for (ExpressionSyntax e = element; e is InvocationExpressionSyntax inv; e = inv.Expression is MemberAccessExpressionSyntax m ? m.Expression : null!)
        {
            if (c.SemanticModel.GetSymbolInfo(inv, c.CancellationToken).Symbol is not IMethodSymbol call) return;
            if (Opens(call)) return;
            root = call;
            if (inv.Expression is not MemberAccessExpressionSyntax) break;
        }
        if (root == null) return;
        // Only a gpu-cs call (or an extension on Ui, as QuietFields are): a page's own helper may return its element open.
        bool onUi = types.IsUi(root.ContainingType) || root.ReducedFrom != null && types.IsUi(root.ReceiverType);
        if (!onUi) return;
        c.ReportDiagnostic(Diagnostic.Create(UsingDoesntOpen, element.GetLocation(), root.Name));
    }

    private static bool Opens(IMethodSymbol m) =>
        (m.ReducedFrom ?? m).GetAttributes().Any(a => a.AttributeClass is { Name: "OpensAttribute", ContainingNamespace.Name: "UI" });

    // GPUCS005: using (ui.Box()...OnClick(m).Begin()) ui.Icon(...); with no Label or Tooltip.
    private static void Using(SyntaxNodeAnalysisContext c, Types types)
    {
        var u = (UsingStatementSyntax)c.Node;
        if (u.Expression is InvocationExpressionSyntax used) NotOpened(c, types, used);
        if (u.Expression is not InvocationExpressionSyntax opened) return;
        if (opened.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Begin" } begin)
        {
            if (!Chain(begin.Expression).Any(n => n == "OnClick") || Chain(begin.Expression).Any(n => n is "Label" or "Tooltip")) return;
            if (begin.Expression is InvocationExpressionSyntax made && Named(Root(made), "Label", "Tooltip")) return;
        }
        else
        {
            // using (ui.Row(onClick: m)): a container that opens as it's made.
            InvocationExpressionSyntax root = Root(opened);
            bool clicks = Named(root, "OnClick") || Chain(opened).Any(n => n == "OnClick");
            bool named = Named(root, "Label", "Tooltip") || Chain(opened).Any(n => n is "Label" or "Tooltip");
            if (!clicks || named) return;
        }
        StatementSyntax[] body = u.Statement is BlockSyntax b ? [.. b.Statements] : [u.Statement];
        if (body.Length == 0) return;
        foreach (StatementSyntax s in body)
        {
            if (s is not ExpressionStatementSyntax { Expression: InvocationExpressionSyntax inv }) return;
            if (c.SemanticModel.GetSymbolInfo(Root(inv), c.CancellationToken).Symbol is not IMethodSymbol made
                || !types.IsUi(made.ContainingType) || made.Name != "Icon") return;
        }
        c.ReportDiagnostic(Diagnostic.Create(UnnamedIconButton, u.Expression.GetLocation(), "This clickable element"));
    }

    // "Row" or "Column" for the element whose using (... .Begin()) block this call is in, if its chain says which
    // (it starts with ui.Row() or ui.Column() and doesn't set Direction), else null.
    private static string? ParentAxis(SyntaxNode call)
    {
        for (SyntaxNode? n = call.Parent; n != null; n = n.Parent)
        {
            if (n is MemberDeclarationSyntax) return null;
            if (n is not UsingStatementSyntax { Expression: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Begin" } begin } } u
                || u.Expression.Span.Contains(call.Span)) continue;
            string[] chain = [.. Chain(begin.Expression)];
            if (chain.Contains("Direction") || chain.Length == 0) return null;
            return chain[chain.Length - 1] is "Row" or "Column" ? chain[chain.Length - 1] : null;
        }
        return null;
    }

    // The loop the element is made in, if no using (... .Begin()) of another element is closer: under a parent made
    // in the loop, the parent is the one that needs the key.
    private static StatementSyntax? LoopAround(InvocationExpressionSyntax call)
    {
        for (SyntaxNode? n = call.Parent; n != null; n = n.Parent)
        {
            switch (n)
            {
                case UsingStatementSyntax u when u.Expression == null || !u.Expression.Span.Contains(call.Span): return null;
                case ForStatementSyntax or ForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax: return (StatementSyntax)n;
                case MemberDeclarationSyntax or LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax: return null;
            }
        }
        return null;
    }

    private static bool HasKey(InvocationExpressionSyntax made, StatementSyntax loop, SemanticModel model)
    {
        if (ChainHas(made, "Key")) return true;
        // Element<T> e = ui.Text(...); ... e.Key(...): the key goes on the local later in the loop.
        SyntaxNode top = Top(made);
        ISymbol? local = top.Parent switch
        {
            EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax v } => model.GetDeclaredSymbol(v),
            AssignmentExpressionSyntax a when a.Right == top => model.GetSymbolInfo(a.Left).Symbol,
            _ => null,
        };
        if (local == null) return top.Parent is ArgumentSyntax; // passed to a method: it may key it
        return loop.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(i =>
            i.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Key", Expression: IdentifierNameSyntax id }
            && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(id).Symbol, local));
    }

    // The outermost call of the fluent chain an invocation starts: ui.Text(x).Key(1).Bold() for ui.Text(x).
    private static SyntaxNode Top(ExpressionSyntax e)
    {
        SyntaxNode n = e;
        while (n.Parent is MemberAccessExpressionSyntax m && m.Expression == n && m.Parent is InvocationExpressionSyntax i) n = i;
        return n;
    }

    // A call in the chain, or a named argument of the call that made it: .Key(i) or key: i.
    private static bool ChainHas(InvocationExpressionSyntax made, params string[] names)
    {
        if (Named(made, names)) return true;
        SyntaxNode n = made;
        while (n.Parent is MemberAccessExpressionSyntax m && m.Expression == n && m.Parent is InvocationExpressionSyntax i)
        {
            if (names.Contains(m.Name.Identifier.ValueText)) return true;
            n = i;
        }
        return false;
    }

    // ui.Row(key: i) for Key: an argument named for the setting, the call's name with a small first letter.
    private static bool Named(InvocationExpressionSyntax call, params string[] names) =>
        call.ArgumentList.Arguments.Any(a => a.NameColon is { } colon
            && names.Any(n => colon.Name.Identifier.ValueText == char.ToLowerInvariant(n[0]) + n.Substring(1)));

    // The method names of a chain read back from its end: ui.Box().OnClick(m).Key(1) → Key, OnClick, Box.
    private static System.Collections.Generic.IEnumerable<string> Chain(ExpressionSyntax e)
    {
        while (e is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax m })
        {
            yield return m.Name.Identifier.ValueText;
            e = m.Expression;
        }
    }

    // The first call of a chain: ui.Icon(p) in ui.Icon(p).Size(16).Key(1).
    private static InvocationExpressionSyntax Root(InvocationExpressionSyntax inv)
    {
        while (inv.Expression is MemberAccessExpressionSyntax { Expression: InvocationExpressionSyntax inner }) inv = inner;
        return inv;
    }

    // [Keyed]: the call keys what it makes.
    private static bool Keyed(IMethodSymbol m) =>
        m.GetAttributes().Any(a => a.AttributeClass is { Name: "KeyedAttribute", ContainingNamespace.Name: "UI" });

    private static IOperation Unwrap(IOperation value)
    {
        while (value is IConversionOperation conv) value = conv.Operand;
        return value;
    }

    private static bool OneOrLess(IOperation value)
    {
        value = Unwrap(value);
        if (value is IInvocationOperation { TargetMethod.Name: "Px", Arguments.Length: 1 } px) return OneOrLess(px.Arguments[0].Value);
        return value.ConstantValue is { HasValue: true, Value: var v } && v is int or float or double && System.Convert.ToDouble(v) is >= 0 and <= 1;
    }

    private static string Text(IOperation value) => value.Syntax.ToString();
}
