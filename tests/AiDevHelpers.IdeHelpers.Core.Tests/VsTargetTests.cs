using AiDevHelpers.IdeHelpers.Core;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Core.Tests;

public sealed class VsTargetTests
{
    private static VsInstance Vs(int pid, string? solution) =>
        new(pid, $"AiDevHelpers.VS.{pid}", solution, DateTime.UtcNow, "VisualStudio", Array.Empty<string>());

    [Fact]
    public void NoInstancesIsAnError()
    {
        var target = VsTarget.PickEmpty(Array.Empty<VsInstance>());

        Assert.Null(target.Pid);
        Assert.Contains("No Visual Studio instance is running", target.Error);
    }

    [Fact]
    public void OnlyInstancesWithASolutionIsAnError()
    {
        var target = VsTarget.PickEmpty(new[] { Vs(10, @"F:\repo\A.slnx") });

        Assert.Null(target.Pid);
        Assert.Contains("has a solution open", target.Error);
    }

    [Fact]
    public void AnEmptyInstanceIsChosen()
    {
        var target = VsTarget.PickEmpty(new[] { Vs(10, @"F:\repo\A.slnx"), Vs(11, null) });

        Assert.Equal(11, target.Pid);
        Assert.Null(target.Error);
    }

    [Fact]
    public void VsCodeInstancesAreIgnored()
    {
        var vscode = new VsInstance(12, "AiDevHelpers.VsCode.12", null, DateTime.UtcNow, "VsCode", Array.Empty<string>());

        var target = VsTarget.PickEmpty(new[] { vscode });

        Assert.Null(target.Pid);
        Assert.Contains("No Visual Studio instance is running", target.Error);
    }
}
