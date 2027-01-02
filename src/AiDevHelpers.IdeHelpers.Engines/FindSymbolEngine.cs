using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace AiDevHelpers.IdeHelpers.Engines;

/// <summary>Status of a findSymbol request.</summary>
public enum FindSymbolStatus
{
    Found,
    NotFound,
    NoMatch,
    Ambiguous,
    FileNotInSolution,
    LoadFailed,
}

/// <summary>One declaration returned by findSymbol. Lines and columns are 1-based; end columns are inclusive.</summary>
public sealed record FindSymbolDeclaration(
    string Kind,
    string ContainingType,
    string Name,
    int Line,
    int Column,
    int StartLine,
    int StartColumn,
    int EndLine,
    int EndColumn);

/// <summary>Result of a findSymbol request.</summary>
public sealed record FindSymbolResult(
    FindSymbolStatus Status,
    IReadOnlyList<FindSymbolDeclaration> Declarations);

/// <summary>Locates declarations by name, kind, containing type and selector.</summary>
public static class FindSymbolEngine
{
    // "type" matches any type declaration; the other kinds match exactly.
    private static readonly HashSet<string> KnownKinds = new(StringComparer.Ordinal)
    {
        "type", "class", "struct", "interface", "record", "enum", "delegate",
        "method", "constructor", "primaryConstructor", "destructor", "operator", "indexer",
        "property", "event", "field", "enumMember",
        "parameter", "recordPositionalParameter", "lambdaParameter",
        "local", "localConst", "localFunction", "foreach", "catch", "typeParameter",
        "outVar", "pattern", "queryVariable", "tupleElement",
    };

    // Kinds returned only when the request names them; a bare name never returns these.
    private static readonly HashSet<string> ExplicitOnlyKinds = new(StringComparer.Ordinal)
    {
        "constructor", "primaryConstructor",
    };

    private static readonly HashSet<string> TypeKinds = new(StringComparer.Ordinal)
    {
        "class", "struct", "interface", "record", "enum", "delegate",
    };

    /// <summary>Finds declarations. Throws <see cref="OperationCanceledException"/> when <paramref name="cancellation"/> is signalled
    /// between its phases, so a timed-out lookup stops instead of running to completion.</summary>
    public static FindSymbolResult Find(
        string source,
        string name,
        int? line,
        int? column,
        string? kind,
        string? containingType,
        CancellationToken cancellation = default)
    {
        // A column is a position inside a line: refuse it without a line, and refuse bad input outright.
        if (string.IsNullOrEmpty(name)
            || (column is not null && line is null)
            || (line is not null && line < 1)
            || (column is not null && column < 1)
            || (kind is not null && !KnownKinds.Contains(kind)))
        {
            return Empty(FindSymbolStatus.NoMatch);
        }

        cancellation.ThrowIfCancellationRequested();
        var tree = CSharpSyntaxTree.ParseText(source);
        var root = tree.GetRoot();
        var text = tree.GetText();
        cancellation.ThrowIfCancellationRequested();
        if (line is int checkedLine && checkedLine > text.Lines.Count)
        {
            return Empty(FindSymbolStatus.NoMatch);
        }

        // NotFound means the name is declared nowhere in active code (comments, strings and disabled #if text do not count).
        var nameDeclared = root.DescendantTokens().Any(t =>
            t.IsKind(SyntaxKind.IdentifierToken) && t.ValueText == name && t.Parent is not IdentifierNameSyntax);

        var found = new List<(FindSymbolDeclaration Declaration, string SymbolKey)>();

        foreach (var node in root.DescendantNodes())
        {
            foreach (var candidate in Candidates(node, name, kind))
            {
                var identifierPosition = text.Lines.GetLinePosition(candidate.Identifier.SpanStart);
                var declaredLine = identifierPosition.Line + 1;
                var declaredColumn = identifierPosition.Character + 1;

                if (line is int wantedLine && declaredLine != wantedLine)
                {
                    continue;
                }

                if (column is int wantedColumn && declaredColumn != wantedColumn)
                {
                    continue;
                }

                var path = ContainingPath(node);
                if (containingType is not null && !PathEndsWith(path, containingType))
                {
                    continue;
                }

                var start = text.Lines.GetLinePosition(StartOf(candidate.Declaration, text));
                var end = text.Lines.GetLinePosition(candidate.Declaration.Span.End - 1);
                var declaration = new FindSymbolDeclaration(
                    Kind: candidate.Kind,
                    ContainingType: string.Join(".", path.Where(s => s.IsType).Select(s => s.Display)),
                    Name: candidate.Name,
                    Line: declaredLine,
                    Column: declaredColumn,
                    StartLine: start.Line + 1,
                    StartColumn: start.Character + 1,
                    EndLine: end.Line + 1,
                    EndColumn: end.Character + 1);

                // The key includes the containing path, so same-named members of different types are distinct symbols.
                found.Add((declaration, string.Join(".", path.Select(s => s.Display)) + "|" + candidate.SymbolKey));
            }
        }

        if (found.Count == 0)
        {
            return Empty(nameDeclared ? FindSymbolStatus.NoMatch : FindSymbolStatus.NotFound);
        }

        // Partial parts of one symbol share a key and are returned together; distinct symbols are ambiguous.
        var symbols = found.Select(f => f.SymbolKey).Distinct(StringComparer.Ordinal).Count();
        var declarations = found.Select(f => f.Declaration).ToList();
        return symbols > 1
            ? new FindSymbolResult(FindSymbolStatus.Ambiguous, declarations)
            : new FindSymbolResult(FindSymbolStatus.Found, declarations);
    }

    private static FindSymbolResult Empty(FindSymbolStatus status) =>
        new(status, Array.Empty<FindSymbolDeclaration>());

    private sealed record Candidate(string Kind, string Name, SyntaxToken Identifier, SyntaxNode Declaration, string SymbolKey);

    // One step of the containing path: a namespace, or a type with its type-parameter count.
    private sealed record PathSegment(string Name, int? Arity, string Display, bool IsType);

    // Yields the declarations a node can contribute for this name and requested kind.
    private static IEnumerable<Candidate> Candidates(SyntaxNode node, string name, string? kind)
    {
        switch (node)
        {
            case BaseTypeDeclarationSyntax type when type.Identifier.ValueText == name:
            {
                var typeKind = TypeKindOf(type);
                if (Wants(kind, typeKind))
                {
                    yield return new Candidate(typeKind, name, type.Identifier, type, "type:" + name);
                }

                // A class or record with a parameter list has a primary constructor, returned only when asked for.
                var primaryParameters = PrimaryParameterListOf(type);
                if (kind == "primaryConstructor" && primaryParameters is not null)
                {
                    yield return new Candidate("primaryConstructor", name, type.Identifier, type,
                        "primaryConstructor" + primaryParameters);
                }

                break;
            }

            case DelegateDeclarationSyntax del when del.Identifier.ValueText == name:
                if (Wants(kind, "delegate"))
                {
                    yield return new Candidate("delegate", name, del.Identifier, del, "type:" + name);
                }

                break;

            case ConstructorDeclarationSyntax ctor when ctor.Identifier.ValueText == name:
                if (kind == "constructor")
                {
                    yield return new Candidate("constructor", name, ctor.Identifier, ctor, "constructor" + ctor.ParameterList);
                }

                break;

            case DestructorDeclarationSyntax dtor when "~" + dtor.Identifier.ValueText == name:
                if (Wants(kind, "destructor"))
                {
                    yield return new Candidate("destructor", name, dtor.Identifier, dtor, "destructor");
                }

                break;

            case MethodDeclarationSyntax method when method.Identifier.ValueText == name:
                if (Wants(kind, "method"))
                {
                    yield return new Candidate("method", name, method.Identifier, method, "method" + method.ParameterList);
                }

                break;

            case OperatorDeclarationSyntax op when op.OperatorToken.ValueText == name:
                if (Wants(kind, "operator"))
                {
                    yield return new Candidate("operator", name, op.OperatorToken, op, "operator" + op.ParameterList);
                }

                break;

            case IndexerDeclarationSyntax indexer when name == "this":
                if (Wants(kind, "indexer"))
                {
                    yield return new Candidate("indexer", name, indexer.ThisKeyword, indexer, "indexer");
                }

                break;

            case PropertyDeclarationSyntax property when property.Identifier.ValueText == name:
                if (Wants(kind, "property"))
                {
                    yield return new Candidate("property", name, property.Identifier, property, "property");
                }

                break;

            case EnumMemberDeclarationSyntax member when member.Identifier.ValueText == name:
                if (Wants(kind, "enumMember"))
                {
                    yield return new Candidate("enumMember", name, member.Identifier, member, "enumMember:" + name);
                }

                break;

            case VariableDeclaratorSyntax variable when variable.Identifier.ValueText == name:
                foreach (var candidate in VariableCandidates(variable, name, kind))
                {
                    yield return candidate;
                }

                break;

            case ParameterSyntax parameter when parameter.Identifier.ValueText == name:
            {
                var parameterKind = ParameterKindOf(parameter);
                if (Wants(kind, parameterKind))
                {
                    yield return new Candidate(parameterKind, name, parameter.Identifier, parameter,
                        parameterKind + parameter.SpanStart);
                }

                break;
            }

            case TupleElementSyntax element when element.Identifier.ValueText == name:
                if (Wants(kind, "tupleElement"))
                {
                    yield return new Candidate("tupleElement", name, element.Identifier, element,
                        "tupleElement" + element.SpanStart);
                }

                break;

            case TypeParameterSyntax typeParameter when typeParameter.Identifier.ValueText == name:
                if (Wants(kind, "typeParameter"))
                {
                    yield return new Candidate("typeParameter", name, typeParameter.Identifier, typeParameter,
                        "typeParameter" + typeParameter.SpanStart);
                }

                break;

            case ForEachStatementSyntax forEach when forEach.Identifier.ValueText == name:
                if (Wants(kind, "foreach"))
                {
                    yield return new Candidate("foreach", name, forEach.Identifier, forEach,
                        "foreach" + forEach.SpanStart);
                }

                break;

            case CatchDeclarationSyntax catchDecl when catchDecl.Identifier.ValueText == name:
                if (Wants(kind, "catch"))
                {
                    yield return new Candidate("catch", name, catchDecl.Identifier, catchDecl,
                        "catch" + catchDecl.SpanStart);
                }

                break;

            case SingleVariableDesignationSyntax designation when designation.Identifier.ValueText == name:
            {
                // An out argument or a pattern variable.
                var designationKind = designation.Parent?.Parent is ArgumentSyntax ? "outVar" : "pattern";
                if (Wants(kind, designationKind))
                {
                    yield return new Candidate(designationKind, name, designation.Identifier, designation,
                        designationKind + designation.SpanStart);
                }

                break;
            }

            case FromClauseSyntax from when from.Identifier.ValueText == name:
                if (Wants(kind, "queryVariable"))
                {
                    yield return new Candidate("queryVariable", name, from.Identifier, from, "queryVariable" + from.SpanStart);
                }

                break;

            case LocalFunctionStatementSyntax localFunction when localFunction.Identifier.ValueText == name:
                if (Wants(kind, "localFunction"))
                {
                    yield return new Candidate("localFunction", name, localFunction.Identifier, localFunction,
                        "localFunction" + localFunction.ParameterList);
                }

                break;
        }
    }

    // Field, event and local declarators. Each variable is its own symbol.
    private static IEnumerable<Candidate> VariableCandidates(VariableDeclaratorSyntax variable, string name, string? kind)
    {
        var declaration = variable.Parent?.Parent;
        switch (declaration)
        {
            case FieldDeclarationSyntax field:
                if (Wants(kind, "field"))
                {
                    yield return new Candidate("field", name, variable.Identifier, field, "field" + variable.SpanStart);
                }

                break;

            case EventFieldDeclarationSyntax:
                if (Wants(kind, "event"))
                {
                    yield return new Candidate("event", name, variable.Identifier, declaration, "event" + variable.SpanStart);
                }

                break;

            case LocalDeclarationStatementSyntax local:
                var localKind = local.Modifiers.Any(m => m.IsKind(SyntaxKind.ConstKeyword)) ? "localConst" : "local";
                if (Wants(kind, localKind))
                {
                    yield return new Candidate(localKind, name, variable.Identifier, local, localKind + variable.SpanStart);
                }

                break;
        }
    }

    // Matches a requested kind against a declaration kind. "type" covers every type declaration.
    private static bool Wants(string? requested, string actual)
    {
        if (requested is null)
        {
            return !ExplicitOnlyKinds.Contains(actual);
        }

        return requested == actual || (requested == "type" && TypeKinds.Contains(actual));
    }

    private static ParameterListSyntax? PrimaryParameterListOf(BaseTypeDeclarationSyntax type) => type switch
    {
        ClassDeclarationSyntax c => c.ParameterList,
        RecordDeclarationSyntax r => r.ParameterList,
        _ => null,
    };

    private static string TypeKindOf(BaseTypeDeclarationSyntax type) => type switch
    {
        StructDeclarationSyntax => "struct",
        InterfaceDeclarationSyntax => "interface",
        RecordDeclarationSyntax => "record",
        EnumDeclarationSyntax => "enum",
        _ => "class",
    };

    private static string ParameterKindOf(ParameterSyntax parameter)
    {
        if (parameter.Parent is SimpleLambdaExpressionSyntax)
        {
            return "lambdaParameter";
        }

        var owner = parameter.Parent?.Parent;
        return owner switch
        {
            RecordDeclarationSyntax => "recordPositionalParameter",
            ParenthesizedLambdaExpressionSyntax => "lambdaParameter",
            _ => "parameter",
        };
    }

    // The range starts at a doc comment on the first token when there is one, otherwise at the first token of the
    // declaration (its attributes included). Plain comments are not part of the range.
    private static int StartOf(SyntaxNode declaration, SourceText text)
    {
        var first = declaration.GetFirstToken();
        foreach (var trivia in first.LeadingTrivia)
        {
            if (trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia)
                || trivia.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia))
            {
                // The range starts at the first non-blank character of the line the doc comment starts on.
                var line = text.Lines.GetLineFromPosition(trivia.SpanStart);
                var lineText = line.ToString();
                return line.Start + (lineText.Length - lineText.TrimStart().Length);
            }
        }

        return declaration.SpanStart;
    }

    // Namespaces and enclosing types, outermost first. A type's display includes its type parameters: Box<T>.
    private static List<PathSegment> ContainingPath(SyntaxNode node)
    {
        var path = new List<PathSegment>();
        for (var current = node.Parent; current is not null; current = current.Parent)
        {
            if (current is BaseNamespaceDeclarationSyntax ns)
            {
                path.Insert(0, new PathSegment(ns.Name.ToString(), null, ns.Name.ToString(), false));
            }
            else if (current is BaseTypeDeclarationSyntax type)
            {
                var typeParameters = type is TypeDeclarationSyntax typeDeclaration ? typeDeclaration.TypeParameterList : null;
                var parameters = typeParameters is null
                    ? new List<string>()
                    : typeParameters.Parameters.Select(p => p.Identifier.ValueText).ToList();
                var display = parameters.Count == 0
                    ? type.Identifier.ValueText
                    : type.Identifier.ValueText + "<" + string.Join(",", parameters) + ">";
                path.Insert(0, new PathSegment(type.Identifier.ValueText, parameters.Count, display, true));
            }
        }

        return path;
    }

    // A requested containing type matches when its segments end the path. A segment with <T,U> must match that arity;
    // a segment without brackets matches any arity.
    private static bool PathEndsWith(List<PathSegment> path, string requested)
    {
        var wanted = requested.Split('.');
        if (wanted.Length > path.Count)
        {
            return false;
        }

        for (var i = 0; i < wanted.Length; i++)
        {
            var segment = path[path.Count - wanted.Length + i];
            var part = wanted[i];
            var open = part.IndexOf('<');
            var wantedName = open < 0 ? part : part.Substring(0, open);
            if (segment.Name != wantedName)
            {
                return false;
            }

            if (open >= 0)
            {
                var wantedArity = part.Substring(open + 1, part.Length - open - 2).Split(',').Length;
                if (segment.Arity != wantedArity)
                {
                    return false;
                }
            }
        }

        return true;
    }
}
