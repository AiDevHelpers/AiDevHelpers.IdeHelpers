using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace AiDevHelpers.IdeHelpers.Engines;

// Body, local type and string conversions.
internal static partial class ConvertEngine
{
    // A method between an expression body and a block: "=> e;" becomes "{ return e; }" (or "{ e; }" when void), and a block of one return
    // statement becomes "=> e;". Anything else is refused.
    private static async Task<MethodEditPlan> BodyShapeAsync(
        Solution solution, DocumentId documentId, Document document, SourceText text, SemanticModel model, SyntaxNode? node, bool toExpression, MethodEditPlan plan)
    {
        var method = node?.AncestorsAndSelf().OfType<MethodDeclarationSyntax>().FirstOrDefault();
        if (method is null || model.GetDeclaredSymbol(method) is not IMethodSymbol symbol)
        {
            plan.Reasons.Add(Strings.Get("ConvertNotAMethod"));
            return plan;
        }

        TextChange change;
        if (toExpression)
        {
            if (method.Body is not { Statements.Count: 1 } block || block.Statements[0] is not ReturnStatementSyntax { Expression: { } value } || symbol.ReturnsVoid)
            {
                plan.Reasons.Add(Strings.Get("ConvertNotOneReturn"));
                return plan;
            }

            change = new TextChange(method.Body!.Span, "=> " + value.WithoutTrivia() + ";");
        }
        else
        {
            if (method.ExpressionBody is null || method.SemicolonToken.IsKind(SyntaxKind.None))
            {
                plan.Reasons.Add(Strings.Get("ConvertNotExpressionBody"));
                return plan;
            }

            var expression = method.ExpressionBody.Expression.WithoutTrivia().ToString();
            var statement = symbol.ReturnsVoid ? expression + ";" : "return " + expression + ";";
            change = new TextChange(TextSpan.FromBounds(method.ExpressionBody.SpanStart, method.SemicolonToken.Span.End), "{ " + statement + " }");
        }

        var changes = new Dictionary<DocumentId, List<TextChange>> { [documentId] = new List<TextChange> { change } };
        var edited = await MethodEditEngine.ApplyAsync(solution, changes, plan.Divergent).ConfigureAwait(false);
        edited = await EditChecks.FormatFileAsync(edited, documentId, plan).ConfigureAwait(false);
        await EditChecks.CheckNewDiagnosticsAsync(solution, edited, new[] { documentId }, plan).ConfigureAwait(false);
        plan.Files.Add(document.FilePath ?? "");
        plan.Warnings.Add(Strings.Get("MethodEditWarnUnseen"));
        if (!plan.Refused)
        {
            plan.Result = edited;
        }

        return plan;
    }

    // "var x = e;" becomes the explicit type of e, or an explicit type whose initializer has exactly that type becomes "var". Anything
    // else (anonymous types, no initializer, a different type) is refused.
    private static async Task<MethodEditPlan> LocalTypeAsync(
        Solution solution, DocumentId documentId, Document document, SourceText text, SemanticModel model, SyntaxNode? node, bool toVar, MethodEditPlan plan)
    {
        var declaration = node?.AncestorsAndSelf().OfType<LocalDeclarationStatementSyntax>().FirstOrDefault()?.Declaration;
        var variable = declaration?.Variables.FirstOrDefault();
        if (declaration is null || variable?.Initializer is null)
        {
            plan.Reasons.Add(Strings.Get("ConvertNotALocal"));
            return plan;
        }

        var initializer = variable.Initializer.Value;
        var initType = model.GetTypeInfo(initializer).Type;
        if (initType is null || initType.IsAnonymousType || initType.TypeKind == TypeKind.Error)
        {
            plan.Reasons.Add(Strings.Get("ConvertNoNameableType"));
            return plan;
        }

        TextChange change;
        if (toVar)
        {
            var declared = model.GetTypeInfo(declaration.Type).Type;
            if (declaration.Type.IsVar || declared is null || !SymbolEqualityComparer.Default.Equals(declared, initType))
            {
                plan.Reasons.Add(Strings.Get("ConvertNotSameType"));
                return plan;
            }

            change = new TextChange(declaration.Type.Span, "var");
        }
        else
        {
            if (!declaration.Type.IsVar)
            {
                plan.Reasons.Add(Strings.Get("ConvertAlreadyExplicit"));
                return plan;
            }

            change = new TextChange(declaration.Type.Span, initType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));
        }

        var changes = new Dictionary<DocumentId, List<TextChange>> { [documentId] = new List<TextChange> { change } };
        var edited = await MethodEditEngine.ApplyAsync(solution, changes, plan.Divergent).ConfigureAwait(false);
        edited = await EditChecks.FormatFileAsync(edited, documentId, plan).ConfigureAwait(false);
        await EditChecks.CheckNewDiagnosticsAsync(solution, edited, new[] { documentId }, plan).ConfigureAwait(false);
        plan.Files.Add(document.FilePath ?? "");
        plan.Warnings.Add(Strings.Get("MethodEditWarnUnseen"));
        if (!plan.Refused)
        {
            plan.Result = edited;
        }

        return plan;
    }

    private static async Task<MethodEditPlan> ApplyAndCheckAsync(Solution solution, DocumentId documentId, Document document, TextChange change, MethodEditPlan plan)
    {
        var changes = new Dictionary<DocumentId, List<TextChange>> { [documentId] = new List<TextChange> { change } };
        var edited = await MethodEditEngine.ApplyAsync(solution, changes, plan.Divergent).ConfigureAwait(false);
        edited = await EditChecks.FormatFileAsync(edited, documentId, plan).ConfigureAwait(false);
        await EditChecks.CheckNewDiagnosticsAsync(solution, edited, new[] { documentId }, plan).ConfigureAwait(false);
        plan.Files.Add(document.FilePath ?? "");
        plan.Warnings.Add(Strings.Get("MethodEditWarnUnseen"));
        if (!plan.Refused)
        {
            plan.Result = edited;
        }

        return plan;
    }

    // "a" + x + "b" becomes $"a{x}b". Every operand must be a string literal or of type string; braces in literal text are doubled.
    private static async Task<MethodEditPlan> StringToInterpolationAsync(
        Solution solution, DocumentId documentId, Document document, SourceText text, SemanticModel model, SyntaxNode root, int line, MethodEditPlan plan)
    {
        var lineSpan = text.Lines[line - 1].Span;
        var chain = root.DescendantNodes().OfType<BinaryExpressionSyntax>()
            .Where(b => b.IsKind(SyntaxKind.AddExpression) && lineSpan.Contains(b.Span) && model.GetTypeInfo(b).Type?.SpecialType == SpecialType.System_String)
            .OrderByDescending(b => b.Span.Length)
            .FirstOrDefault();
        if (chain is null)
        {
            plan.Reasons.Add(Strings.Get("ConvertNotStringConcat"));
            return plan;
        }

        var operands = new List<ExpressionSyntax>();
        void Flatten(ExpressionSyntax e)
        {
            if (e is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression } b && model.GetTypeInfo(b).Type?.SpecialType == SpecialType.System_String)
            {
                Flatten(b.Left);
                Flatten(b.Right);
            }
            else
            {
                operands.Add(e);
            }
        }

        Flatten(chain);
        var pieces = new System.Text.StringBuilder("$\"");
        foreach (var operand in operands)
        {
            if (operand is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } literal)
            {
                var content = literal.Token.ValueText.Replace("{", "{{").Replace("}", "}}");
                pieces.Append(content.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t"));
            }
            else if (model.GetTypeInfo(operand).Type?.SpecialType == SpecialType.System_String)
            {
                pieces.Append("{" + operand.WithoutTrivia() + "}");
            }
            else
            {
                plan.Reasons.Add(Strings.Get("ConvertInterpolationOperand"));
                return plan;
            }
        }

        pieces.Append('"');
        return await ApplyAndCheckAsync(solution, documentId, document, new TextChange(chain.Span, pieces.ToString()), plan).ConfigureAwait(false);
    }

    // Every var local in the file whose type is nameable becomes that type, or every top-level string concatenation becomes an
    // interpolation. A site that cannot be converted is left as it is and counted in the reply, so one odd line does not block the rest.
    private static async Task<MethodEditPlan> FileWideAsync(
        Solution solution, DocumentId documentId, Document document, SourceText text, SemanticModel model, SyntaxNode root, string kind, MethodEditPlan plan)
    {
        var changes = new List<TextChange>();
        var skipped = 0;
        if (kind == "var-to-explicit-file")
        {
            foreach (var declaration in root.DescendantNodes().OfType<VariableDeclarationSyntax>().Where(d => d.Type.IsVar))
            {
                var initializer = declaration.Variables.FirstOrDefault()?.Initializer?.Value;
                var type = initializer is null ? null : model.GetTypeInfo(initializer).Type;
                if (type is null || type.IsAnonymousType || type.TypeKind == TypeKind.Error || declaration.Variables.Count != 1)
                {
                    skipped++;
                    continue;
                }

                changes.Add(new TextChange(declaration.Type.Span, type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
            }
        }
        else
        {
            foreach (var chain in root.DescendantNodes().OfType<BinaryExpressionSyntax>()
                .Where(b => b.IsKind(SyntaxKind.AddExpression) && model.GetTypeInfo(b).Type?.SpecialType == SpecialType.System_String
                    && b.Parent is not BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression }))
            {
                var operands = new List<ExpressionSyntax>();
                void Flatten(ExpressionSyntax e)
                {
                    if (e is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression } b && model.GetTypeInfo(b).Type?.SpecialType == SpecialType.System_String)
                    {
                        Flatten(b.Left);
                        Flatten(b.Right);
                    }
                    else
                    {
                        operands.Add(e);
                    }
                }

                Flatten(chain);
                var ok = true;
                var pieces = new System.Text.StringBuilder("$\"");
                foreach (var operand in operands)
                {
                    if (operand is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } literal)
                    {
                        pieces.Append(literal.Token.ValueText.Replace("{", "{{").Replace("}", "}}").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t"));
                    }
                    else if (model.GetTypeInfo(operand).Type?.SpecialType == SpecialType.System_String)
                    {
                        pieces.Append("{" + operand.WithoutTrivia() + "}");
                    }
                    else
                    {
                        ok = false;
                        break;
                    }
                }

                if (!ok)
                {
                    skipped++;
                    continue;
                }

                pieces.Append('"');
                changes.Add(new TextChange(chain.Span, pieces.ToString()));
            }
        }

        if (changes.Count == 0)
        {
            plan.Reasons.Add(Strings.Get("ConvertFileNothing"));
            return plan;
        }

        var edits = new Dictionary<DocumentId, List<TextChange>> { [documentId] = changes };
        var edited = await MethodEditEngine.ApplyAsync(solution, edits, plan.Divergent).ConfigureAwait(false);
        edited = await EditChecks.FormatFileAsync(edited, documentId, plan).ConfigureAwait(false);
        await EditChecks.CheckNewDiagnosticsAsync(solution, edited, new[] { documentId }, plan).ConfigureAwait(false);
        plan.Files.Add(document.FilePath ?? "");
        plan.Warnings.Add(Strings.Format("ConvertFileDone", changes.Count, skipped));
        plan.Warnings.Add(Strings.Get("MethodEditWarnUnseen"));
        if (!plan.Refused)
        {
            plan.Result = edited;
        }

        return plan;
    }
}
