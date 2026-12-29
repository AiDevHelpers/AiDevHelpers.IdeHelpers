using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace AiDevHelpers.IdeHelpers.Engines;

/// <summary>The document a plan names by file path and line.</summary>
internal static class EditDocument
{
    /// <summary>
    /// The document at <paramref name="file"/> and its text, when <paramref name="line"/> is in it. Null, with the reason added to
    /// <paramref name="plan"/>, when the solution has no such file or the line is out of range.
    /// </summary>
    public static async Task<(DocumentId Id, Document Document, SourceText Text)?> LoadAsync(Solution solution, string file, int line, MethodEditPlan plan)
    {
        var id = solution.GetDocumentIdsWithFilePath(file).FirstOrDefault();
        var document = id is null ? null : solution.GetDocument(id);
        if (document is null)
        {
            plan.Reasons.Add(Strings.Format("NoRoslynDocumentFor", file));
            return null;
        }

        var text = await document.GetTextAsync().ConfigureAwait(false);
        if (line < 1 || line > text.Lines.Count)
        {
            plan.Reasons.Add(Strings.Format("LineOutOfRange", line, file));
            return null;
        }

        return (id!, document, text);
    }
}
