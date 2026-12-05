using AiDevHelpers.IdeHelpers.Common;
using AiDevHelpers.Common.Processes;

namespace AiDevHelpers.IdeHelpers.Dotnet;

/// <summary>Creates the solution with <c>dotnet new</c>: the bare <c>sln</c> template with <c>--format</c>, or a listed solution template.</summary>
public sealed class DotnetSolutionBackend(RunCommand run) : ISolutionBackend
{
    public string Name => "dotnet";

    public async Task<BackendResult> CreateAsync(SolutionCreate create, CancellationToken ct)
    {
        var bare = string.Equals(create.Template, "sln", StringComparison.OrdinalIgnoreCase);
        var arguments = bare
            ? new List<string> { "new", "sln", "--format", create.Format.ToLowerInvariant(), "-n", create.Name, "-o", create.FolderFull }
            : ["new", create.Template, "-n", create.Name, "-o", create.FolderFull];
        var result = await run(new CommandRequest
        {
            FileName = "dotnet",
            Arguments = arguments,
            WorkingDirectory = create.Root,
            Timeout = TimeSpan.FromMinutes(5),
        }, ct);
        return new BackendResult(result.Success, result.StdErr.Length > 0 ? result.StdErr : result.StdOut);
    }
}
