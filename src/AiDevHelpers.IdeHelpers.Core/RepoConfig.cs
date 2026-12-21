using System;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AiDevHelpers.IdeHelpers.Core;

/// <summary>Wait and cap limits from the "eventFilter" object, with their defaults.</summary>
public sealed record EventFilterSettings(int WaitSeconds = 120, int MaxEvents = 20, int MaxEventTextChars = 300, int MaxSummaryMessageChars = 200, int MaxReplyChars = 6000);

/// <summary>
/// The per-repo settings file <c>.claude/aidevhelpers.json</c>, kept next to the solution.
/// Holds the preferred IDE used when several instances have the same solution open.
/// Writes keep keys this code does not know about.
/// </summary>
public static class RepoConfig
{
    private const string PreferredIdeKey = "preferredIde";
    private const string EventFilterKey = "eventFilter";

    /// <summary>The old location, read only until the new file exists: <c>&lt;solution folder&gt;\.claude\aidevhelpers.json</c>.</summary>
    private static string LegacyPathFor(string solutionPath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(solutionPath)) ?? string.Empty, ".claude", "aidevhelpers.json");

    /// <summary>The config path for a solution: <c>&lt;solution folder&gt;\.aidevhelpers\settings.json</c>.</summary>
    public static string PathFor(string solutionPath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(solutionPath)) ?? string.Empty, ".aidevhelpers", "settings.json");

    // The file to read: the new one, or the old one until the new one exists.
    private static string ReadPathFor(string solutionPath)
    {
        var path = PathFor(solutionPath);
        return File.Exists(path) ? path : LegacyPathFor(solutionPath);
    }

    /// <summary>The stored preferred IDE ("VisualStudio" or "VsCode"), or null when none is stored.</summary>
    public static string? PreferredIde(string solutionPath)
    {
        var path = ReadPathFor(solutionPath);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var root = JObject.Parse(File.ReadAllText(path));
            return root[PreferredIdeKey] is JValue { Type: JTokenType.String } ide ? (string?)ide : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    /// <summary>Stores the preferred IDE, keeping any other keys already in the file.</summary>
    public static void SetPreferredIde(string solutionPath, string ide)
    {
        if (ide is not ("VisualStudio" or "VsCode"))
        {
            throw new ArgumentException("Use VisualStudio or VsCode.", nameof(ide));
        }

        var path = PathFor(solutionPath);
        var root = ReadObject(ReadPathFor(solutionPath));
        root[PreferredIdeKey] = ide;

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonConvert.SerializeObject(root, Formatting.Indented) + "\n");
    }

    /// <summary>
    /// The "eventFilter" object: wait and cap limits (plan 9). Each field is optional. A value outside its range falls back to
    /// the default and is named in the warnings, so a bad setting never fails a call.
    /// </summary>
    public static (EventFilterSettings Settings, IReadOnlyList<string> Warnings) ReadEventFilter(string solutionPath)
    {
        var defaults = new EventFilterSettings();
        var path = ReadPathFor(solutionPath);
        if (!File.Exists(path))
        {
            return (defaults, []);
        }

        JObject? root;
        try
        {
            root = JObject.Parse(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return (defaults, ["aidevhelpers.json could not be read; default limits used: " + ex.Message]);
        }

        if (root?[EventFilterKey] is not JObject section)
        {
            return (defaults, []);
        }

        var warnings = new List<string>();
        var settings = new EventFilterSettings(
            WaitSeconds: WholeNumber(section, "waitSeconds", defaults.WaitSeconds, 1, 3600, warnings),
            MaxEvents: WholeNumber(section, "maxEvents", defaults.MaxEvents, 1, 200, warnings),
            MaxEventTextChars: WholeNumber(section, "maxEventTextChars", defaults.MaxEventTextChars, 20, 10000, warnings),
            MaxSummaryMessageChars: WholeNumber(section, "maxSummaryMessageChars", defaults.MaxSummaryMessageChars, 20, 2000, warnings),
            MaxReplyChars: WholeNumber(section, "maxReplyChars", defaults.MaxReplyChars, 500, 50000, warnings));
        return (settings, warnings);
    }

    private static int WholeNumber(JObject section, string key, int fallback, int min, int max, List<string> warnings)
    {
        if (!section.TryGetValue(key, out var node) || node is null)
        {
            return fallback;
        }

        if (node is JValue { Type: JTokenType.Integer } value && (long)value >= min && (long)value <= max)
        {
            return (int)value;
        }

        warnings.Add($"eventFilter.{key} must be a whole number from {min} to {max}; default {fallback} used.");
        return fallback;
    }

    private static JObject ReadObject(string path)
    {
        if (!File.Exists(path))
        {
            return new JObject();
        }

        // A malformed file throws, so its contents are never overwritten silently.
        return JObject.Parse(File.ReadAllText(path));
    }
}
