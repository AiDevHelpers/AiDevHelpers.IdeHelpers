namespace AiDevHelpers.Bridge;

/// <summary>The backend a new solution is created with, or why none can be used. Exactly one of Backend and Error is set.</summary>
public sealed record BackendChoice(string? Backend, string? Note, string? Error);

/// <summary>
/// Picks the backend for a new solution. An explicit <c>backend</c> wins. <c>auto</c> reads the repo setting first, then the
/// global setting, else dotnet. Only dotnet is built so far; Visual Studio and VS Code are refused or fall back with a note.
/// </summary>
public static class BackendSelection
{
    private static readonly string[] Built = ["dotnet"];
    private static readonly string[] Known = ["auto", "dotnet", "vs", "vscode"];

    public static BackendChoice Choose(string requested, string? repoPreferred, string? globalPreferred)
    {
        var name = string.IsNullOrWhiteSpace(requested) ? "auto" : requested.Trim().ToLowerInvariant();
        if (!Known.Contains(name))
        {
            return new BackendChoice(null, null, $"Unknown backend {requested}. Use auto or dotnet.");
        }

        if (name == "auto")
        {
            var preferred = !string.IsNullOrWhiteSpace(repoPreferred) ? repoPreferred : globalPreferred;
            if (string.IsNullOrWhiteSpace(preferred) || preferred.Trim().ToLowerInvariant() == "dotnet")
            {
                return new BackendChoice("dotnet", null, null);
            }

            return new BackendChoice(
                "dotnet",
                $"The preferred IDE {preferred.Trim()} has no solution backend yet; created with dotnet.",
                null);
        }

        if (Built.Contains(name))
        {
            return new BackendChoice(name, null, null);
        }

        return new BackendChoice(null, null, $"The {name} backend is not available yet. Use auto or dotnet.");
    }
}
