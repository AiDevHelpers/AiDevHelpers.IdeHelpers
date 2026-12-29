using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace AiDevHelpers.IdeHelpers.Engines;

// Type and property shape conversions.
internal static partial class ConvertEngine
{
    // A class becomes a record only where that is lossless: it declares no Equals, GetHashCode or ToString of its own, no operators, and
    // no base class other than object. Reference equality of instances would change, so a class that is compared by reference is not
    // checked here; the reply says so.
    private static async Task<MethodEditPlan> ClassToRecordAsync(
        Solution solution, DocumentId documentId, Document document, SourceText text, SemanticModel model, SyntaxNode? node, string keyword, MethodEditPlan plan)
    {
        var type = node?.AncestorsAndSelf().OfType<ClassDeclarationSyntax>().FirstOrDefault();
        if (type is null || model.GetDeclaredSymbol(type) is not INamedTypeSymbol symbol)
        {
            plan.Reasons.Add(Strings.Get("EditTypeNotAType"));
            return plan;
        }

        var overrides = type.Members.OfType<MethodDeclarationSyntax>().Any(m => m.Identifier.ValueText is "Equals" or "GetHashCode" or "ToString")
            || type.Members.OfType<OperatorDeclarationSyntax>().Any();
        var baseNotObject = symbol.BaseType is not null && symbol.BaseType.SpecialType != SpecialType.System_Object;
        var finalizer = type.Members.OfType<DestructorDeclarationSyntax>().Any();
        var virtualMember = type.Members.Any(m => m.Modifiers.Any(x => x.IsKind(SyntaxKind.VirtualKeyword) || x.IsKind(SyntaxKind.AbstractKeyword) || x.IsKind(SyntaxKind.SealedKeyword)));
        if (overrides || baseNotObject || type.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword)) || (keyword == "struct" && (finalizer || virtualMember || type.Modifiers.Any(m => m.IsKind(SyntaxKind.AbstractKeyword) || m.IsKind(SyntaxKind.SealedKeyword)))))
        {
            plan.Reasons.Add(Strings.Get("ConvertNotLosslessRecord"));
            return plan;
        }

        var change = new TextChange(type.Keyword.Span, keyword);
        plan.Warnings.Add(keyword == "struct" ? Strings.Get("ConvertStructCheckCopies") : Strings.Get("ConvertRecordCheckEquality"));
        return await ApplyAndCheckAsync(solution, documentId, document, change, plan).ConfigureAwait(false);
    }

    // A property with only a getter and a method with no parameters: the uses are rewritten between Name and Name(). A property with a setter
    // is refused, since a method cannot assign it.
    private static async Task<MethodEditPlan> PropertyMethodAsync(
        Solution solution, DocumentId documentId, Document document, SourceText text, SemanticModel model, SyntaxNode? node, bool toMethod, MethodEditPlan plan)
    {
        var symbol = node?.AncestorsAndSelf().Select(n => model.GetDeclaredSymbol(n)).FirstOrDefault(s => s is IPropertySymbol or IMethodSymbol);
        if (toMethod && symbol is IPropertySymbol property)
        {
            if (property.SetMethod is not null || property.IsIndexer || property.GetMethod is null)
            {
                plan.Reasons.Add(Strings.Get("ConvertPropertyShape"));
                return plan;
            }

            var declaration = property.DeclaringSyntaxReferences.Select(r => r.GetSyntax()).OfType<PropertyDeclarationSyntax>().FirstOrDefault();
            if (declaration is null)
            {
                plan.Reasons.Add(Strings.Get("ConvertPropertyShape"));
                return plan;
            }

            // A lone return becomes an expression body; any other block moves to the method whole, so no statement is lost.
            var accessor = declaration.AccessorList?.Accessors.FirstOrDefault();
            var block = accessor?.Body;
            var getter = (declaration.ExpressionBody ?? accessor?.ExpressionBody)?.Expression.ToString()
                ?? (block is { Statements.Count: 1 } && block.Statements[0] is ReturnStatementSyntax { Expression: { } value } ? value.ToString() : null);
            if (getter is null && block is null)
            {
                plan.Reasons.Add(Strings.Get("ConvertPropertyShape"));
                return plan;
            }

            var attributes = string.Concat(declaration.AttributeLists.Select(l => l.ToString() + " "));
            var access = declaration.Modifiers.ToString();
            var methodText = attributes + access + " " + property.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat) + " Get" + property.Name + "()"
                + (getter is null ? " " + block!.ToString() : " => " + getter + ";");
            var changes = new Dictionary<DocumentId, List<TextChange>> { [documentId] = new List<TextChange> { new TextChange(declaration.Span, methodText) } };
            var refs = await MethodEditEngine.CollectReferencesAsync(solution, property).ConfigureAwait(false);
            refs.RemoveAll(r => r.DocumentId == documentId && declaration.Span.Contains(r.Span));
            foreach (var reference in refs)
            {
                var refDocument = solution.GetDocument(reference.DocumentId);
                var refRoot = refDocument is null ? null : await refDocument.GetSyntaxRootAsync().ConfigureAwait(false);
                var token = refRoot?.FindToken(reference.Span.Start);
                if (token is null || token.Value.Text != property.Name)
                {
                    plan.Reasons.Add(Strings.Get("ConvertPropertyUseUnknown"));
                    return plan;
                }

                if (!changes.TryGetValue(reference.DocumentId, out var list))
                {
                    changes[reference.DocumentId] = list = new List<TextChange>();
                }

                list.Add(new TextChange(reference.Span, "Get" + property.Name + "()"));
            }

            var edited = await MethodEditEngine.ApplyAsync(solution, changes, plan.Divergent).ConfigureAwait(false);
            edited = await EditChecks.FormatFileAsync(edited, documentId, plan).ConfigureAwait(false);
            await EditChecks.CheckNewDiagnosticsAsync(solution, edited, changes.Keys, plan).ConfigureAwait(false);
            plan.Files.AddRange(changes.Keys.Select(id => solution.GetDocument(id)!.FilePath ?? id.ToString()));
            plan.Warnings.Add(Strings.Format("ConvertPropertyToMethodDone", property.Name, refs.Count));
            return plan.Complete(edited);
        }

        return await MethodToPropertyAsync(solution, documentId, document, model, node, plan).ConfigureAwait(false);
    }

    // "{ get; } = literal;" becomes "=> literal;": only a constant initializer, since an expression body re-evaluates on every read and
    // a constant does not change. "=> e;" becomes "{ get { return e; } }".
    private static async Task<MethodEditPlan> PropertyBodyAsync(
        Solution solution, DocumentId documentId, Document document, SourceText text, SemanticModel model, SyntaxNode? node, bool toExpression, MethodEditPlan plan)
    {
        var property = node?.AncestorsAndSelf().OfType<PropertyDeclarationSyntax>().FirstOrDefault();
        if (property is null || model.GetDeclaredSymbol(property) is not IPropertySymbol)
        {
            plan.Reasons.Add(Strings.Get("ConvertNotAProperty"));
            return plan;
        }

        TextChange change;
        if (toExpression)
        {
            var accessors = property.AccessorList?.Accessors ?? default;
            var autoGet = accessors.Count == 1 && accessors[0].Keyword.IsKind(SyntaxKind.GetKeyword) && accessors[0].Body is null && accessors[0].ExpressionBody is null;
            if (!autoGet || property.Initializer?.Value is not LiteralExpressionSyntax literal || property.SemicolonToken.IsKind(SyntaxKind.None))
            {
                plan.Reasons.Add(Strings.Get("ConvertAutoShape"));
                return plan;
            }

            change = new TextChange(TextSpan.FromBounds(property.AccessorList!.SpanStart, property.SemicolonToken.Span.End), "=> " + literal.WithoutTrivia() + ";");
        }
        else
        {
            if (property.ExpressionBody is null || property.SemicolonToken.IsKind(SyntaxKind.None))
            {
                plan.Reasons.Add(Strings.Get("ConvertNotExpressionBodyProperty"));
                return plan;
            }

            change = new TextChange(TextSpan.FromBounds(property.ExpressionBody.SpanStart, property.SemicolonToken.Span.End),
                "{ get { return " + property.ExpressionBody.Expression.WithoutTrivia() + "; } }");
        }

        return await ApplyAndCheckAsync(solution, documentId, document, change, plan).ConfigureAwait(false);
    }

    // A method with no parameters, one return of an expression, and a non-void return becomes "Type Name => expr;"; calls "Name()" become "Name".
    private static async Task<MethodEditPlan> MethodToPropertyAsync(
        Solution solution, DocumentId documentId, Document document, SemanticModel model, SyntaxNode? node, MethodEditPlan plan)
    {
        var declaration = node?.AncestorsAndSelf().OfType<MethodDeclarationSyntax>().FirstOrDefault();
        if (declaration is null || model.GetDeclaredSymbol(declaration) is not IMethodSymbol symbol)
        {
            plan.Reasons.Add(Strings.Get("ConvertNotAMethod"));
            return plan;
        }

        var expression = declaration.ExpressionBody?.Expression
            ?? (declaration.Body is { Statements.Count: 1 } body && body.Statements[0] is ReturnStatementSyntax { Expression: { } value } ? value : null);
        if (expression is null || symbol.Parameters.Length > 0 || symbol.ReturnsVoid || symbol.IsAsync || symbol.IsGenericMethod || symbol.IsOverride || symbol.IsVirtual
            || symbol.ContainingType.TypeKind == TypeKind.Interface || symbol.ExplicitInterfaceImplementations.Length > 0)
        {
            plan.Reasons.Add(Strings.Get("ConvertMethodShape"));
            return plan;
        }

        var access = declaration.Modifiers.ToString();
        var propertyText = (access.Length > 0 ? access + " " : "") + symbol.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)
            + " " + symbol.Name + " => " + expression.WithoutTrivia() + ";";
        var changes = new Dictionary<DocumentId, List<TextChange>> { [documentId] = new List<TextChange> { new TextChange(declaration.Span, propertyText) } };
        var references = await MethodEditEngine.CollectReferencesAsync(solution, symbol).ConfigureAwait(false);
        references.RemoveAll(r => r.DocumentId == documentId && declaration.Span.Contains(r.Span));
        foreach (var reference in references)
        {
            var refDocument = solution.GetDocument(reference.DocumentId);
            var refRoot = refDocument is null ? null : await refDocument.GetSyntaxRootAsync().ConfigureAwait(false);
            var call = refRoot is null ? null : CallSiteRewriter.CallOf(refRoot.FindToken(reference.Span.Start)) as InvocationExpressionSyntax;
            if (call is null || call.ArgumentList.Arguments.Count > 0)
            {
                plan.Reasons.Add(Strings.Get("ConvertMethodUseNotCall"));
                return plan;
            }

            if (!changes.TryGetValue(reference.DocumentId, out var list))
            {
                changes[reference.DocumentId] = list = new List<TextChange>();
            }

            list.Add(new TextChange(call.Span, symbol.Name));
        }

        var edited = await MethodEditEngine.ApplyAsync(solution, changes, plan.Divergent).ConfigureAwait(false);
        edited = await EditChecks.FormatFileAsync(edited, documentId, plan).ConfigureAwait(false);
        await EditChecks.CheckNewDiagnosticsAsync(solution, edited, changes.Keys, plan).ConfigureAwait(false);
        plan.Files.AddRange(changes.Keys.Select(id => solution.GetDocument(id)!.FilePath ?? id.ToString()));
        plan.Warnings.Add(Strings.Format("ConvertMethodToPropertyDone", symbol.Name, references.Count));
        return plan.Complete(edited);
    }
}
