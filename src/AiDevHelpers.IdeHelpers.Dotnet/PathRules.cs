using AiDevHelpers.IdeHelpers.Common;
namespace AiDevHelpers.IdeHelpers.Dotnet;

/// <summary>Repo-relative path rules, copied from McpBridge Common's ElevationFiles. Keep the two in step.</summary>
internal static class PathRules
{
    public static bool IsSafePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) || path.Contains(':') || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            return false;

        return !path.Replace('\\', '/').Split('/').Any(part => part == "..");
    }

    /// <summary>The path as stored: forward slashes, no leading <c>./</c>.</summary>
    public static string Normalize(string path)
    {
        var text = path.Replace('\\', '/');
        while (text.StartsWith("./", StringComparison.Ordinal))
            text = text[2..];

        return text;
    }
}
