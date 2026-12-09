using System.Collections.Immutable;
using System.Composition;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GpuCs.Analyzers;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(ChildScopeCodeFix)), Shared]
public sealed class ChildScopeCodeFix : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds { get; } = [UiAnalyzer.UsingDoesntOpen.Id];

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        SyntaxNode? root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        SemanticModel? model = await context.Document.GetSemanticModelAsync(context.CancellationToken)
            .ConfigureAwait(false);
        if (root == null || model == null)
        {
            return;
        }

        foreach (Diagnostic diagnostic in context.Diagnostics)
        {
            if (!diagnostic.Properties.ContainsKey(UiAnalyzer.UseColumn)
                || root.FindNode(diagnostic.Location.SourceSpan) is not InvocationExpressionSyntax element)
            {
                continue;
            }

            InvocationExpressionSyntax box = UiAnalyzer.Root(element);
            ExpressionSyntax name = box.Expression is MemberAccessExpressionSyntax member
                ? member.Name
                : box.Expression;
            IdentifierNameSyntax column = SyntaxFactory.IdentifierName("Column").WithTriviaFrom(name);
            InvocationExpressionSyntax replacement = box.ReplaceNode(name, column);
            if (model.GetSymbolInfo(box, context.CancellationToken).Symbol is not IMethodSymbol original
                || model.GetSpeculativeSymbolInfo(box.SpanStart, replacement, SpeculativeBindingOption.BindAsExpression)
                    .Symbol is not IMethodSymbol target
                || !SymbolEqualityComparer.Default.Equals(original.ContainingType, target.ContainingType))
            {
                continue;
            }

            const string Title = "Use Column() to open the child scope";
            context.RegisterCodeFix(CodeAction.Create(Title, _ =>
                Task.FromResult(context.Document.WithSyntaxRoot(root.ReplaceNode(box, replacement))),
                equivalenceKey: Title), diagnostic);
        }
    }
}
