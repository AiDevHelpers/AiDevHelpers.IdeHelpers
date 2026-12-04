namespace AiDevHelpers.Helpers.ProjectHelper;

/// <summary>
/// One solution to create. <paramref name="Folder"/> is repo-relative with forward slashes (empty for the repo root);
/// <paramref name="FolderFull"/> is the same folder as an absolute path.
/// </summary>
public sealed record SolutionCreate(string Root, string Name, string Template, string Format, string Folder, string FolderFull);

public sealed record BackendResult(bool Success, string? Detail);

/// <summary>
/// Makes the solution files. The plan check and the rollback stay in <c>SolutionCreator</c>; a backend only creates.
/// Backends: the .NET SDK (IdeHelpers.Dotnet), Visual Studio and VS Code.
/// </summary>
public interface ISolutionBackend
{
    /// <summary>Short name the plan reports, for example <c>dotnet</c>.</summary>
    string Name { get; }

    Task<BackendResult> CreateAsync(SolutionCreate create, CancellationToken ct);
}
