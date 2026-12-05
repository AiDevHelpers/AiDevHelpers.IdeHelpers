using AiDevHelpers.IdeHelpers.Core;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Core.Tests;

public sealed class PreferredIdeFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pref-" + Guid.NewGuid().ToString("N"));

    public PreferredIdeFileTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public void ReadsThePreferredIdeKey()
    {
        var path = Path.Combine(_dir, "aidevhelpers.json");
        File.WriteAllText(path, "{ \"preferredIde\": \"dotnet\", \"other\": 1 }");

        Assert.Equal("dotnet", PreferredIdeFile.Read(path));
    }

    [Fact]
    public void MissingFileGivesNull()
    {
        Assert.Null(PreferredIdeFile.Read(Path.Combine(_dir, "missing.json")));
    }

    [Fact]
    public void BrokenFileGivesNullInsteadOfThrowing()
    {
        var path = Path.Combine(_dir, "aidevhelpers.json");
        File.WriteAllText(path, "{ broken");

        Assert.Null(PreferredIdeFile.Read(path));
    }
}
