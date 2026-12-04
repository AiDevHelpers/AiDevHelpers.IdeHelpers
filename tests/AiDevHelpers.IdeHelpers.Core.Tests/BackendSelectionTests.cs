using AiDevHelpers.Bridge;
using Xunit;

namespace AiDevHelpers.Bridge.Tests;

public sealed class BackendSelectionTests
{
    [Fact]
    public void AutoWithNoPreferenceUsesDotnet()
    {
        var choice = BackendSelection.Choose("auto", repoPreferred: null, globalPreferred: null);

        Assert.Equal("dotnet", choice.Backend);
        Assert.Null(choice.Error);
    }

    [Fact]
    public void ExplicitDotnetIsUsedAsGiven()
    {
        var choice = BackendSelection.Choose("dotnet", repoPreferred: "vscode", globalPreferred: null);

        Assert.Equal("dotnet", choice.Backend);
        Assert.Null(choice.Error);
    }

    [Fact]
    public void ExplicitVsIsUsed()
    {
        var choice = BackendSelection.Choose("vs", repoPreferred: null, globalPreferred: null);

        Assert.Equal("vs", choice.Backend);
        Assert.Null(choice.Error);
    }

    [Fact]
    public void ExplicitVsCodeIsUsed()
    {
        var choice = BackendSelection.Choose("vscode", repoPreferred: null, globalPreferred: null);

        Assert.Equal("vscode", choice.Backend);
        Assert.Null(choice.Error);
    }

    [Fact]
    public void AutoUsesAPreferredVsCodeSetting()
    {
        var choice = BackendSelection.Choose("auto", repoPreferred: "vscode", globalPreferred: null);

        Assert.Equal("vscode", choice.Backend);
        Assert.Null(choice.Note);
    }

    [Fact]
    public void AutoPrefersTheRepoSettingOverTheGlobalOne()
    {
        var choice = BackendSelection.Choose("auto", repoPreferred: "dotnet", globalPreferred: "vs");

        Assert.Equal("dotnet", choice.Backend);
        Assert.Null(choice.Note);
    }

    [Fact]
    public void UnknownBackendIsRefused()
    {
        var choice = BackendSelection.Choose("nope", repoPreferred: null, globalPreferred: null);

        Assert.Null(choice.Backend);
        Assert.Contains("nope", choice.Error);
    }
}
