using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AiDevHelpers.IdeHelpers.Core;

/// <summary>A custom solution backend the user registered in the global settings: a pinned .exe to run.</summary>
public sealed record CustomBackendEntry(string Name, string Command, IReadOnlyList<string> Args, string Sha256);

/// <summary>The valid entries, and one message per rejected entry or a broken file.</summary>
public sealed record CustomBackendParse(IReadOnlyList<CustomBackendEntry> Entries, IReadOnlyList<string> Errors);

/// <summary>
/// Reads <c>customBackends</c> from the global settings file only. A repo cannot define a backend (decided 2026-12-04).
/// Each entry is an absolute path to a .exe with a pinned SHA-256. Built-in names cannot be reused.
/// </summary>
public static class CustomBackendRegistry
{
    private static readonly string[] BuiltIn = ["auto", "dotnet", "vs", "vscode"];
    private static readonly Regex NamePattern = new("^[a-z][a-z0-9-]{1,31}$", RegexOptions.CultureInvariant);
    private static readonly Regex HashPattern = new("^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant);

    /// <summary>Parses the custom backend registry JSON.</summary>
    public static CustomBackendParse Parse(string json)
    {
        var entries = new List<CustomBackendEntry>();
        var errors = new List<string>();
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return new CustomBackendParse(entries, new[] { "The settings file is not valid JSON." });
        }

        if (root?["customBackends"] is not JsonArray list)
        {
            return new CustomBackendParse(entries, errors);
        }

        foreach (var item in list)
        {
            var name = item?["name"]?.GetValue<string>() ?? string.Empty;
            var command = item?["command"]?.GetValue<string>() ?? string.Empty;
            var sha = item?["sha256"]?.GetValue<string>() ?? string.Empty;
            var args = (item?["args"] as JsonArray)?.Select(a => a?.GetValue<string>() ?? string.Empty).ToList() ?? new List<string>();
            var before = errors.Count;

            if (!NamePattern.IsMatch(name) || BuiltIn.Contains(name))
            {
                errors.Add($"The backend name {name} is not allowed: use 2 to 32 lowercase letters, digits or dashes, not a built-in name.");
            }

            if (!Path.IsPathRooted(command))
            {
                errors.Add($"The command for {name} must be an absolute path.");
            }
            else if (!string.Equals(Path.GetExtension(command), ".exe", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"The command for {name} must be a .exe file; scripts are refused.");
            }

            if (!HashPattern.IsMatch(sha))
            {
                errors.Add($"The sha256 for {name} must be 64 hex characters.");
            }

            if (errors.Count == before)
            {
                entries.Add(new CustomBackendEntry(name, command, args, sha.ToLowerInvariant()));
            }
        }

        return new CustomBackendParse(entries, errors);
    }
}
