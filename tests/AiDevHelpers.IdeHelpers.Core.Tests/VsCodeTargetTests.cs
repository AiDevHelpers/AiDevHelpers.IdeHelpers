using AiDevHelpers.IdeHelpers.Core;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Core.Tests;

public sealed class VsCodeTargetTests
{
    private static VsInstance Code(int pid, string? folder) =>
        new(pid, $"AiDevHelpers.VsCode.{pid}", folder, DateTime.UtcNow, "VsCode", Array.Empty<string>());

    [Fact]
    public void NoInstancesIsAnError()
    {
        var target = VsCodeTarget.Pick(Array.Empty<VsInstance>());

        Assert.Null(target.Pid);
        Assert.Contains("No VS Code instance is running", target.Error);
    }

    [Fact]
    public void AnInstanceIsChosenWhateverItsFolder()
    {
        var target = VsCodeTarget.Pick(new[] { Code(20, @"F:\repo"), Code(21, null) });

        Assert.Equal(20, target.Pid);
        Assert.Null(target.Error);
    }

    [Fact]
    public void VisualStudioInstancesAreIgnored()
    {
        var vs = new VsInstance(30, "AiDevHelpers.VS.30", null, DateTime.UtcNow, "VisualStudio", Array.Empty<string>());

        var target = VsCodeTarget.Pick(new[] { vs });

        Assert.Null(target.Pid);
        Assert.Contains("No VS Code instance is running", target.Error);
    }
}
