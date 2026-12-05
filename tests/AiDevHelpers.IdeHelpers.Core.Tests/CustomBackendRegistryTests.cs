using AiDevHelpers.IdeHelpers.Core;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Core.Tests;

public sealed class CustomBackendRegistryTests
{
    private const string GoodHash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public void ReadsAValidEntry()
    {
        var json = $"{{ \"customBackends\": [ {{ \"name\": \"mytool\", \"command\": \"C:/tools/mytool.exe\", \"args\": [\"serve\"], \"sha256\": \"{GoodHash}\" }} ] }}";

        var result = CustomBackendRegistry.Parse(json);

        var entry = Assert.Single(result.Entries);
        Assert.Equal("mytool", entry.Name);
        Assert.Equal(new[] { "serve" }, entry.Args);
        Assert.Empty(result.Errors);
    }

    [Theory]
    [InlineData("auto")]
    [InlineData("dotnet")]
    [InlineData("vs")]
    [InlineData("vscode")]
    public void BuiltInNamesCannotBeRegistered(string name)
    {
        var result = CustomBackendRegistry.Parse(Entry(name, @"C:\tools\t.exe", GoodHash));

        Assert.Empty(result.Entries);
        Assert.Contains(result.Errors, e => e.Contains(name));
    }

    [Fact]
    public void ScriptsAreRefused()
    {
        var result = CustomBackendRegistry.Parse(Entry("mytool", @"C:\tools\run.cmd", GoodHash));

        Assert.Empty(result.Entries);
        Assert.Contains(result.Errors, e => e.Contains(".exe"));
    }

    [Fact]
    public void RelativePathsAreRefused()
    {
        var result = CustomBackendRegistry.Parse(Entry("mytool", @"tools\mytool.exe", GoodHash));

        Assert.Empty(result.Entries);
        Assert.Contains(result.Errors, e => e.Contains("absolute"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("zz23456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")]
    public void MalformedHashIsRefused(string hash)
    {
        var result = CustomBackendRegistry.Parse(Entry("mytool", @"C:\tools\mytool.exe", hash));

        Assert.Empty(result.Entries);
        Assert.Contains(result.Errors, e => e.Contains("sha256"));
    }

    [Fact]
    public void BrokenJsonGivesAnErrorNotAnException()
    {
        var result = CustomBackendRegistry.Parse("{ broken");

        Assert.Empty(result.Entries);
        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public void AMissingListIsEmpty()
    {
        var result = CustomBackendRegistry.Parse("{ \"preferredIde\": \"dotnet\" }");

        Assert.Empty(result.Entries);
        Assert.Empty(result.Errors);
    }

    private static string Entry(string name, string command, string hash) =>
        $"{{ \"customBackends\": [ {{ \"name\": \"{name}\", \"command\": \"{command.Replace("\\", "\\\\")}\", \"args\": [], \"sha256\": \"{hash}\" }} ] }}";
}
