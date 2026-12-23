using AiDevHelpers.IdeHelpers.Vs;
using Newtonsoft.Json.Linq;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Vs.Tests;

public sealed class PackageUpdateBatchTests
{
    private sealed class FakeInstaller : IPackageInstallSeam
    {
        public List<string> Calls { get; } = [];
        public Func<string, int, Exception?> Fails { get; set; } = (_, _) => null;
        private int _attempt;

        public Task<object?> FindProjectAsync(string path) => Task.FromResult<object?>(path.EndsWith("missing.csproj") ? null : path);

        public Task InstallAsync(object project, string package, string version)
        {
            Calls.Add($"{project} {package} {version}");
            var error = Fails(package, ++_attempt);
            return error is null ? Task.CompletedTask : Task.FromException(error);
        }

        public Task SaveAsync(object project)
        {
            Calls.Add($"save {project}");
            return Task.CompletedTask;
        }
    }

    private static PackageUpdateBatch Batch(FakeInstaller installer) => new(installer, _ => Task.CompletedTask, attempts: 3);

    private static PackageUpdateItem Item(string project, string package) => new(project, package, "2.0.0");

    [Fact]
    public void Parse_refuses_an_empty_or_incomplete_list()
    {
        Assert.Throws<ArgumentException>(() => PackageUpdateBatch.Parse(JToken.Parse("{}")));
        Assert.Throws<ArgumentException>(() => PackageUpdateBatch.Parse(JToken.Parse("{\"items\":[]}")));
        Assert.Throws<ArgumentException>(() => PackageUpdateBatch.Parse(JToken.Parse("{\"items\":[{\"project\":\"a.csproj\",\"package\":\"P\"}]}")));
    }

    [Fact]
    public void Parse_reads_every_item()
    {
        var items = PackageUpdateBatch.Parse(JToken.Parse("{\"items\":[{\"project\":\"a.csproj\",\"package\":\"P\",\"version\":\"1.2.3\"}]}"));
        Assert.Equal(new PackageUpdateItem("a.csproj", "P", "1.2.3"), Assert.Single(items));
    }

    [Fact]
    public async Task An_installed_item_is_saved()
    {
        var installer = new FakeInstaller();
        var result = Assert.Single(await Batch(installer).RunAsync([Item("a.csproj", "P")]));
        Assert.True(result.ok);
        Assert.Equal(["a.csproj P 2.0.0", "save a.csproj"], installer.Calls);
    }

    [Fact]
    public async Task One_failure_does_not_stop_the_rest()
    {
        var installer = new FakeInstaller { Fails = (package, _) => package == "Bad" ? new IOException("boom") : null };
        var results = await Batch(installer).RunAsync([Item("missing.csproj", "P"), Item("a.csproj", "Bad"), Item("a.csproj", "Good")]);
        Assert.Equal([false, false, true], results.Select(r => r.ok));
        Assert.Contains("missing.csproj", results[0].error);
        Assert.Equal("boom", results[1].error);
    }

    [Fact]
    public async Task A_project_that_is_still_loading_is_retried()
    {
        var installer = new FakeInstaller { Fails = (_, attempt) => attempt < 3 ? new InvalidOperationException("not loaded") : null };
        Assert.True(Assert.Single(await Batch(installer).RunAsync([Item("a.csproj", "P")])).ok);
    }

    [Fact]
    public async Task Retries_stop_and_report_the_error()
    {
        var installer = new FakeInstaller { Fails = (_, _) => new InvalidOperationException("not loaded") };
        var result = Assert.Single(await Batch(installer).RunAsync([Item("a.csproj", "P")]));
        Assert.False(result.ok);
        Assert.Equal("not loaded", result.error);
        Assert.Equal(3, installer.Calls.Count);
    }
}
