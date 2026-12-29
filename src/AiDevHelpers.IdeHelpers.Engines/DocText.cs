using System.Text.RegularExpressions;

namespace AiDevHelpers.IdeHelpers.Engines;

/// <summary>Makes caller-supplied text safe inside an XML doc comment, keeping the doc tags the caller wrote on purpose.</summary>
internal static class DocText
{
    private static readonly Regex Unsafe = new(
        @"&(?!(amp|lt|gt|quot|apos|#\d+|#x[0-9a-fA-F]+);)|<(?!/?(see|seealso|paramref|typeparamref|c|code|para|list|listheader|item|term|description|br|b|i|a|em|strong|example|inheritdoc)(?=[\s/>]))");

    public static string Escape(string text) => Unsafe.Replace(text, m => m.Value == "&" ? "&amp;" : "&lt;");
}
