using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AiDevHelpers.IdeHelpers.Core;

/// <summary>Reads <c>preferredIde</c> from an <c>aidevhelpers.json</c> settings file. A missing or unreadable file gives null.</summary>
public static class PreferredIdeFile
{
    /// <summary>Reads the preferred IDE name from a file, or returns null when it is absent.</summary>
    public static string? Read(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var root = JObject.Parse(File.ReadAllText(path));
            return root["preferredIde"] is JValue { Type: JTokenType.String } ide ? (string?)ide : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }
}
