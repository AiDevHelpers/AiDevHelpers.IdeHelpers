namespace AiDevHelpers.IdeHelpers.Core;

/// <summary>The Visual Studio instance a new solution is created in. Exactly one of Pid and Error is set.</summary>
public sealed record VsTargetChoice(int? Pid, string? Error);

/// <summary>
/// Picks the Visual Studio instance to create a solution in. Creation needs an instance with no solution open, because DTE
/// would close the open one. Other IDEs are ignored.
/// </summary>
public static class VsTarget
{
    /// <summary>Picks the Visual Studio target when no instance is open.</summary>
    public static VsTargetChoice PickEmpty(IReadOnlyList<VsInstance> instances)
    {
        var vs = instances.Where(i => string.Equals(i.Ide, "VisualStudio", StringComparison.OrdinalIgnoreCase)).ToList();
        if (vs.Count == 0)
        {
            return new VsTargetChoice(null, "No Visual Studio instance is running. Start Visual Studio with no solution, then plan again.");
        }

        var empty = vs.FirstOrDefault(i => string.IsNullOrWhiteSpace(i.SolutionPath));
        if (empty is null)
        {
            return new VsTargetChoice(null, "Every running Visual Studio instance has a solution open. Close one, or start an empty instance, then plan again.");
        }

        return new VsTargetChoice(empty.Pid, null);
    }
}
