namespace AiDevHelpers.IdeHelpers.Core;

/// <summary>The VS Code instance a new solution's folder is opened in. Exactly one of Pid and Error is set.</summary>
public sealed record VsCodeTargetChoice(int? Pid, string? Error);

/// <summary>
/// Picks the VS Code instance that opens a solution folder. VS Code has no solution API, so any running instance will do; the
/// folder open replaces that window's folder. Other IDEs are ignored.
/// </summary>
public static class VsCodeTarget
{
    /// <summary>Picks the VS Code instance to target.</summary>
    public static VsCodeTargetChoice Pick(IReadOnlyList<VsInstance> instances)
    {
        var code = instances.Where(i => string.Equals(i.Ide, "VsCode", StringComparison.OrdinalIgnoreCase)).ToList();
        if (code.Count == 0)
        {
            return new VsCodeTargetChoice(null, "No VS Code instance is running. Open VS Code, then plan again.");
        }

        return new VsCodeTargetChoice(code[0].Pid, null);
    }
}
