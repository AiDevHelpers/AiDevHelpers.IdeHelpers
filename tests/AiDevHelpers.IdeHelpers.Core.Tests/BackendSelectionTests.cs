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
        var choice = BackendSelection.Choose("dotnet", repoPreferred: "vs", globalPreferred: null);

        Assert.Equal("dotnet", choice.Backend);
        Assert.Null(choice.Error);
    }

    [Fact]
    public void AutoPrefersTheRepoSettingOverTheGlobalOne()
    {
        var choice = BackendSelection.Choose("auto", repoPreferred: "dotnet", globalPreferred: "vs");

        Assert.Equal("dotnet", choice.Backend);
        Assert.Null(choice.Note);
    }

    [Fact]
    public void AutoFallsBackToTheGlobalSetting()
    {
        var choice = BackendSelection.Choose("auto", repoPreferred: null, globalPreferred: "dotnet");

        Assert.Equal("dotnet", choice.Backend);
    }

    [Theory]
    [InlineData("vs")]
    [InlineData("vscode")]
    public void AutoWithAnUnbuiltPreferredIdeUsesDotnetAndSaysSo(string preferred)
    {
        var choice = BackendSelection.Choose("auto", repoPreferred: preferred, globalPreferred: null);

        Assert.Equal("dotnet", choice.Backend);
        Assert.Contains(preferred, choice.Note);
        Assert.Null(choice.Error);
    }

    [Theory]
    [InlineData("vs")]
    [InlineData("vscode")]
    public void ExplicitUnbuiltBackendIsRefused(string requested)
    {
        var choice = BackendSelection.Choose(requested, repoPreferred: null, globalPreferred: null);

        Assert.Null(choice.Backend);
        Assert.Contains("not available yet", choice.Error);
    }

    [Fact]
    public void UnknownBackendIsRefused()
    {
        var choice = BackendSelection.Choose("nope", repoPreferred: null, globalPreferred: null);

        Assert.Null(choice.Backend);
        Assert.Contains("nope", choice.Error);
    }
}
