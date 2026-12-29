using System;
using Microsoft.CodeAnalysis.CSharp;

namespace AiDevHelpers.IdeHelpers.Engines;

/// <summary>Checks the new name of a rename before Roslyn writes it into the code.</summary>
internal static class RenameNames
{
    public static void Require(string newName)
    {
        var escaped = newName.StartsWith("@", StringComparison.Ordinal);
        var name = escaped ? newName.Substring(1) : newName;
        if (!SyntaxFacts.IsValidIdentifier(name) || (!escaped && SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None))
        {
            throw new ArgumentException(Strings.Format("MemberBadName", newName));
        }
    }
}
