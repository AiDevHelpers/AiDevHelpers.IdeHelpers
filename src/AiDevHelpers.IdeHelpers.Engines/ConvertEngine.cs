using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace AiDevHelpers.IdeHelpers.Engines;

/// <summary>
/// Conversions of one member's shape (<c>ide_convert</c>, units 7.1 to 7.3 and 7.6). Each kind is one rewriter with its own refusals:
/// "field-to-property" encapsulates a private field as a property of the same name and redirects its uses; "null-guards" adds an
/// argument check for each reference-typed parameter at the top of a method; "expression-to-block" and "block-to-expression" convert a
/// property or method body. Pure: the caller applies <see cref="MethodEditPlan.Result"/>.
/// </summary>
internal static partial class ConvertEngine
{
    public static async Task<MethodEditPlan> PlanAsync(Solution solution, string file, int line, string kind, int depth = 0, bool suffix = false)
    {
        var plan = new MethodEditPlan();
        var documentId = solution.GetDocumentIdsWithFilePath(file).FirstOrDefault();
        var document = documentId is null ? null : solution.GetDocument(documentId);
        if (document is null)
        {
            plan.Reasons.Add(Strings.Format("NoRoslynDocumentFor", file));
            return plan;
        }

        var text = await document.GetTextAsync().ConfigureAwait(false);
        if (line < 1 || line > text.Lines.Count)
        {
            plan.Reasons.Add(Strings.Format("LineOutOfRange", line, file));
            return plan;
        }

        var root = await document.GetSyntaxRootAsync().ConfigureAwait(false);
        var model = await document.GetSemanticModelAsync().ConfigureAwait(false);
        var lineText = text.Lines[line - 1].ToString();
        var position = text.Lines[line - 1].Start + (lineText.Length - lineText.TrimStart().Length);
        var node = root!.FindToken(Math.Min(position, root.FullSpan.End)).Parent;
        var eol = text.ToString().Contains("\r\n") ? "\r\n" : "\n";
        switch (kind)
        {
            case "field-to-property":
                return await FieldToPropertyAsync(solution, documentId!, document, text, root, model!, node, eol, plan).ConfigureAwait(false);
            case "null-guards":
                return await NullGuardsAsync(solution, documentId!, document, text, node, eol, plan).ConfigureAwait(false);
            case "expression-to-block":
            case "block-to-expression":
                return await BodyShapeAsync(solution, documentId!, document, text, model!, node, kind == "block-to-expression", plan).ConfigureAwait(false);
            case "var-to-explicit":
            case "explicit-to-var":
                return await LocalTypeAsync(solution, documentId!, document, text, model!, node, kind == "explicit-to-var", plan).ConfigureAwait(false);
            case "string-to-interpolation":
                return await StringToInterpolationAsync(solution, documentId!, document, text, model!, root!, line, plan).ConfigureAwait(false);
            case "class-to-record":
                return await ClassToRecordAsync(solution, documentId!, document, text, model!, node, "record", plan).ConfigureAwait(false);
            case "class-to-struct":
                return await ClassToRecordAsync(solution, documentId!, document, text, model!, node, "struct", plan).ConfigureAwait(false);
            case "var-to-explicit-file":
            case "string-to-interpolation-file":
                return await FileWideAsync(solution, documentId!, document, text, model!, root!, kind, plan).ConfigureAwait(false);
            case "auto-to-expression":
            case "expression-to-auto":
                return await PropertyBodyAsync(solution, documentId!, document, text, model!, node, kind == "auto-to-expression", plan).ConfigureAwait(false);
            case "make-async":
                return await AsyncEngine.PlanAsync(solution, file, line, depth, suffix).ConfigureAwait(false);
            case "property-to-method":
            case "method-to-property":
                return await PropertyMethodAsync(solution, documentId!, document, text, model!, node, kind == "property-to-method", plan).ConfigureAwait(false);
            default:
                plan.Reasons.Add(Strings.Format("ConvertBadKind", kind));
                return plan;
        }
    }
}
