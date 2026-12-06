namespace AiDevHelpers.IdeHelpers.Core;

/// <summary>The backend a new solution is created with, or why none can be used. Exactly one of Backend and Error is set.</summary>
public sealed record BackendChoice(string? Backend, string? Note, string? Error);

/// <summary>
/// Picks the backend for a new solution. An explicit <c>backend</c> wins. <c>auto</c> reads the repo setting, then the global
/// setting, else dotnet. Built-in backends are dotnet, vs and vscode. A registered custom backend (from the global settings) is
/// accepted by name. An unregistered preferred name falls back to dotnet with a note.
/// </summary>
public static class BackendSelection
{
    private static readonly string[] Built = ["dotnet", "vs", "vscode"];
    private static readonly string[] Known = ["auto", "dotnet", "vs", "vscode"];

    /// <summary>Chooses the backend from the requested, repo, and global preferences.</summary>
    public static BackendChoice Choose(string requested, string? repoPreferred, string? globalPreferred, IReadOnlyCollection<string>? customNames = null)
    {
        var custom = customNames ?? Array.Empty<string>();
        var name = string.IsNullOrWhiteSpace(requested) ? "auto" : requested.Trim().ToLowerInvariant();
        var isCustom = custom.Contains(name);
        if (!Known.Contains(name) && !isCustom)
        {
            return new BackendChoice(null, null, $"Unknown backend {requested}. Use auto, dotnet, vs, vscode or a registered custom backend.");
        }

        if (name == "auto")
        {
            var preferred = (!string.IsNullOrWhiteSpace(repoPreferred) ? repoPreferred : globalPreferred)?.Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(preferred))
            {
                return new BackendChoice("dotnet", null, null);
            }

            if (Built.Contains(preferred) || custom.Contains(preferred))
            {
                return new BackendChoice(preferred, null, null);
            }

            return new BackendChoice(
                "dotnet",
                $"The preferred backend {preferred} is not registered; created with dotnet.",
                null);
        }

        return new BackendChoice(name, null, null);
    }
}
