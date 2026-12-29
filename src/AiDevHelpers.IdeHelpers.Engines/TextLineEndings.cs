using Microsoft.CodeAnalysis.Text;

namespace AiDevHelpers.IdeHelpers.Engines;

/// <summary>The line ending a file uses, read from its first line break so the whole text is not copied.</summary>
internal static class TextLineEndings
{
    public static string Eol(this SourceText text)
    {
        var first = text.Lines[0];
        return first.EndIncludingLineBreak - first.End == 2 ? "\r\n" : "\n";
    }
}
