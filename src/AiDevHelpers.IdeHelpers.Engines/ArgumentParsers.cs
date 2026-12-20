using Newtonsoft.Json.Linq;

namespace AiDevHelpers.IdeHelpers.Engines;

/// <summary>Reads the JSON arguments of a bridge request: required and optional values, and the arrays each action takes. Shared by the Visual Studio bridge and the Roslyn helper.</summary>
internal static class ArgumentParsers
{
    /// <summary>The named property of a JSON object, or null when the token is not an object or has no such property.</summary>
    internal static JToken? Property(JToken? args, string name) =>
        args is JObject obj && obj.TryGetValue(name, out var value) ? value : null;

    internal static string? OptionalString(JToken args, string name) =>
        Property(args, name) is { Type: JTokenType.String } value ? (string?)value : null;

    // Reads an optional boolean argument. Returns null when absent or not a boolean, so callers choose the default.
    internal static bool? OptionalBool(JToken args, string name) =>
        Property(args, name) is { Type: JTokenType.Boolean } value ? (bool?)value : null;


    internal static List<(string File, int StartLine, int StartColumn, int EndLine, int EndColumn, string NewText)> ParseEdits(JToken args)
    {
        if (Property(args, "edits") is not { Type: JTokenType.Array } array)
        {
            throw new ArgumentException(Strings.Format("MissingStringArgument", "edits"));
        }

        var edits = new List<(string, int, int, int, int, string)>();
        foreach (var e in array.Children())
        {
            edits.Add((RequireString(e, "file"), RequireInt(e, "startLine"), RequireInt(e, "startColumn"), RequireInt(e, "endLine"), RequireInt(e, "endColumn"), RequireString(e, "newText")));
        }

        return edits;
    }

    // The items array of removeUnused: each {file, line, kind} where kind is "member" (the default) or "type".
    internal static List<(string File, int Line, string Kind)> ParseUnusedItems(JToken args)
    {
        var items = new List<(string File, int Line, string Kind)>();
        if (Property(args, "items") is { Type: JTokenType.Array } array)
        {
            foreach (var e in array.Children())
            {
                items.Add((RequireString(e, "file"), RequireInt(e, "line"), OptionalString(e, "kind") ?? "member"));
            }
        }

        return items;
    }

    // The parameters array of changeSignature, in the new order: each item is a declaration, the old index it keeps (absent for a new
    // parameter) and the argument existing calls get for a new parameter.
    internal static List<NewParameter> ParseNewParameters(JToken args)
    {
        var parameters = new List<NewParameter>();
        if (Property(args, "parameters") is { Type: JTokenType.Array } array)
        {
            foreach (var e in array.Children())
            {
                parameters.Add(new NewParameter(RequireString(e, "declaration"), OptionalInt(e, "fromOld"), OptionalString(e, "valueForCallers")));
            }
        }

        return parameters;
    }

    // The optional callerEdits array of editMethod: each item names a reference (file, line, column) and its replacement text.
    internal static List<CallerEdit> ParseCallerEdits(JToken args)
    {
        var edits = new List<CallerEdit>();
        if (Property(args, "callerEdits") is { Type: JTokenType.Array } array)
        {
            foreach (var e in array.Children())
            {
                edits.Add(new CallerEdit(RequireString(e, "file"), RequireInt(e, "line"), RequireInt(e, "column"), RequireString(e, "newText")));
            }
        }

        return edits;
    }

    // The members array: each item names a field or property, its type, privacy and backing.
    internal static List<MemberSpec> ParseMemberSpecs(JToken args)
    {
        var specs = new List<MemberSpec>();
        if (Property(args, "members") is { Type: JTokenType.Array } array)
        {
            foreach (var e in array.Children())
            {
                var declaration = OptionalString(e, "declaration");
                var spec = new MemberSpec
                {
                    Name = declaration is null ? RequireString(e, "name") : OptionalString(e, "name") ?? "",
                    Type = declaration is null ? RequireString(e, "type") : OptionalString(e, "type") ?? "",
                    Declaration = declaration,
                    Accessibility = OptionalString(e, "accessibility") ?? "",
                    Backing = OptionalString(e, "backing") ?? "auto",
                    Setter = OptionalString(e, "setter") ?? "set",
                    Required = OptionalBool(e, "required") == true,
                    Initializer = OptionalString(e, "initializer"),
                    Summary = OptionalString(e, "summary"),
                };
                spec.Attributes.AddRange(StringList(e, "attributes"));
                specs.Add(spec);
            }
        }

        return specs;
    }

    // The editMember arguments: only the fields that are present change.
    internal static MemberEdit ParseMemberEdit(JToken args)
    {
        var edit = new MemberEdit
        {
            NewDeclaration = OptionalString(args, "declaration"),
            NewName = OptionalString(args, "newName"),
            NewType = OptionalString(args, "newType"),
            Accessibility = OptionalString(args, "accessibility"),
            Backing = OptionalString(args, "backing"),
            Setter = OptionalString(args, "setter"),
            Required = OptionalBool(args, "required"),
            NewSummary = OptionalString(args, "newSummary"),
        };
        edit.AddAttributes.AddRange(StringList(args, "addAttributes"));
        edit.RemoveAttributes.AddRange(StringList(args, "removeAttributes"));
        return edit;
    }

    internal static IEnumerable<string> StringList(JToken element, string name) =>
        Property(element, name) is { Type: JTokenType.Array } array
            ? array.Children().Select(v => (string?)v ?? "").Where(s => s.Length > 0).ToList()
            : new List<string>();

    // The optional newSummary and docs of editMethod: docs is an array of {tag, name, text} for param, typeparam and returns tags.
    internal static DocUpdates ParseDocUpdates(JToken args)
    {
        var updates = new DocUpdates { NewSummary = OptionalString(args, "newSummary") };
        if (Property(args, "docs") is { Type: JTokenType.Array } array)
        {
            foreach (var e in array.Children())
            {
                updates.Items.Add(new DocItem(RequireString(e, "tag"), OptionalString(e, "name"), RequireString(e, "text")));
            }
        }

        return updates;
    }


    internal static int? OptionalInt(JToken args, string name) =>
        Property(args, name) is { Type: JTokenType.Integer } value ? (int?)value : null;

    internal static int RequireInt(JToken args, string name)
    {
        if (Property(args, name) is not { Type: JTokenType.Integer } value)
        {
            throw new ArgumentException(Strings.Format("MissingIntegerArgument", name));
        }

        return (int)value;
    }

    internal static string RequireString(JToken args, string name)
    {
        if (Property(args, name) is not { Type: JTokenType.String } value)
        {
            throw new ArgumentException(Strings.Format("MissingStringArgument", name));
        }

        return (string)value!;
    }
}
