using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AiDevHelpers.IdeHelpers.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Core.Tests;

/// <summary>Reads and writes .claude/aidevhelpers.json next to the solution.</summary>
public sealed class RepoConfigTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "aidevhelpers-repo-config-tests", Guid.NewGuid().ToString("N"));

    public RepoConfigTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private string Solution => Path.Combine(_root, "App.sln");
    [Fact]
    public void SetPreferredIde_WritesToTheAiDevHelpersFolder()
    {
        RepoConfig.SetPreferredIde(Solution, "VsCode");

        Assert.True(File.Exists(Path.Combine(_root, ".aidevhelpers", "settings.json")));
        Assert.False(File.Exists(Path.Combine(_root, ".claude", "aidevhelpers.json")));
    }

    [Fact]
    public void PreferredIde_ReadsTheOldClaudeFileWhenTheNewOneIsMissing()
    {
        Directory.CreateDirectory(Path.Combine(_root, ".claude"));
        File.WriteAllText(Path.Combine(_root, ".claude", "aidevhelpers.json"), """{"preferredIde":"VsCode"}""");

        Assert.Equal("VsCode", RepoConfig.PreferredIde(Solution));
    }

    [Fact]
    public void SetPreferredIde_KeepsTheValuesOfTheOldClaudeFile()
    {
        Directory.CreateDirectory(Path.Combine(_root, ".claude"));
        File.WriteAllText(Path.Combine(_root, ".claude", "aidevhelpers.json"), """{"eventFilter":{"waitSeconds":30}}""");

        RepoConfig.SetPreferredIde(Solution, "VisualStudio");

        var (settings, _) = RepoConfig.ReadEventFilter(Solution);
        Assert.Equal(30, settings.WaitSeconds);
    }


    [Fact]
    public void PreferredIde_NoFile_ReturnsNull()
    {
        Assert.Null(RepoConfig.PreferredIde(Solution));
    }

    [Fact]
    public void ReadEventFilter_NoFile_ReturnsDefaultsAndNoWarnings()
    {
        var (settings, warnings) = RepoConfig.ReadEventFilter(Solution);

        Assert.Equal(new EventFilterSettings(), settings);
        Assert.Empty(warnings);
    }

    [Fact]
    public void ReadEventFilter_ReadsOverrides()
    {
        WriteConfig("{ \"eventFilter\": { \"waitSeconds\": 30, \"maxEvents\": 50, \"maxEventTextChars\": 500, \"maxSummaryMessageChars\": 120, \"maxReplyChars\": 1000 } }");

        var (settings, warnings) = RepoConfig.ReadEventFilter(Solution);

        Assert.Equal(new EventFilterSettings(30, 50, 500, 120, 1000), settings);
        Assert.Empty(warnings);
    }

    [Fact]
    public void ReadEventFilter_MissingFieldsUseDefaults()
    {
        WriteConfig("{ \"eventFilter\": { \"maxEvents\": 5 } }");

        var (settings, _) = RepoConfig.ReadEventFilter(Solution);

        Assert.Equal(new EventFilterSettings(MaxEvents: 5), settings);
    }

    [Fact]
    public void ReadEventFilter_OutOfRangeOrWrongTypeFallsBackWithWarning()
    {
        WriteConfig("{ \"eventFilter\": { \"waitSeconds\": 0, \"maxEvents\": \"ten\", \"maxEventTextChars\": 500 } }");

        var (settings, warnings) = RepoConfig.ReadEventFilter(Solution);

        Assert.Equal(new EventFilterSettings(MaxEventTextChars: 500), settings);
        Assert.Equal(2, warnings.Count);
        Assert.Contains(warnings, w => w.Contains("eventFilter.waitSeconds"));
        Assert.Contains(warnings, w => w.Contains("eventFilter.maxEvents"));
    }

    [Fact]
    public void ReadEventFilter_MalformedFileUsesDefaultsWithWarning()
    {
        WriteConfig("{ not json");

        var (settings, warnings) = RepoConfig.ReadEventFilter(Solution);

        Assert.Equal(new EventFilterSettings(), settings);
        Assert.Single(warnings);
    }

    private void WriteConfig(string json)
    {
        var path = RepoConfig.PathFor(Solution);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, json);
    }

    [Fact]
    public void SetPreferredIde_CreatesFileAndReadsItBack()
    {
        RepoConfig.SetPreferredIde(Solution, "VsCode");

        Assert.Equal("VsCode", RepoConfig.PreferredIde(Solution));
        Assert.True(File.Exists(Path.Combine(_root, ".aidevhelpers", "settings.json")));
    }

    [Fact]
    public void SetPreferredIde_KeepsOtherKeys()
    {
        var path = RepoConfig.PathFor(Solution);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{ \"outputChannels\": { \"build\": \"Build\" } }");

        RepoConfig.SetPreferredIde(Solution, "VisualStudio");

        var json = JObject.Parse(File.ReadAllText(path));
        Assert.Equal("Build", (string?)json["outputChannels"]!["build"]);
        Assert.Equal("VisualStudio", (string?)json["preferredIde"]);
    }

    [Fact]
    public void SetPreferredIde_RejectsUnknownIde()
    {
        Assert.Throws<ArgumentException>(() => RepoConfig.SetPreferredIde(Solution, "Notepad"));
    }

    [Fact]
    public void SetPreferredIde_MalformedFile_ThrowsAndKeepsTheFile()
    {
        var path = RepoConfig.PathFor(Solution);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{ not json");

        Assert.ThrowsAny<JsonException>(() => RepoConfig.SetPreferredIde(Solution, "VsCode"));
        Assert.Equal("{ not json", File.ReadAllText(path));
    }
}

/// <summary>Routing tie-break: a stored preference picks one instance only when two match the same solution.</summary>
[Collection("ProgramData")]
public sealed class PreferredIdeRoutingTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "aidevhelpers-preferred-ide-tests", Guid.NewGuid().ToString("N"));
    private readonly string? _previousProgramData;
    private readonly string _solution;
    private readonly Process _sleeper;

    public PreferredIdeRoutingTests()
    {
        Directory.CreateDirectory(_root);
        _previousProgramData = Environment.GetEnvironmentVariable("ProgramData");
        Environment.SetEnvironmentVariable("ProgramData", _root);
        _solution = Path.Combine(_root, "work", "App.sln");
        Directory.CreateDirectory(Path.GetDirectoryName(_solution)!);
        File.WriteAllText(_solution, string.Empty);

        // Two live processes stand in for two IDE windows. Nothing listens on their pipes, so calls fail
        // with "Could not reach", which names the instance that the router picked.
        _sleeper = Process.Start(new ProcessStartInfo("ping", "-n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true })!;
        WriteManifest(System.Diagnostics.Process.GetCurrentProcess().Id, "VisualStudio");
        WriteManifest(_sleeper.Id, "VsCode");
    }

    public void Dispose()
    {
        if (!_sleeper.HasExited)
        {
            _sleeper.Kill();
        }

        _sleeper.Dispose();
        Environment.SetEnvironmentVariable("ProgramData", _previousProgramData);
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private void WriteManifest(int pid, string ide)
    {
        var manifest = new VsInstance(pid, InstanceRegistry.PipeNameFor(pid), _solution, DateTime.UtcNow, ide, Array.Empty<string>());
        Directory.CreateDirectory(VsInstanceRegistry.Directory);
        File.WriteAllText(Path.Combine(VsInstanceRegistry.Directory, $"{pid}.json"), JsonConvert.SerializeObject(manifest));
    }

    private async Task<JObject> CallHealth(string? ide = null, int? instancePid = null) =>
        JObject.Parse(await IdeInstanceRouter.CallAsync("health", new { }, _solution, CancellationToken.None, ide, instancePid));

    [Fact]
    public async Task Ambiguous_NoPreference_ReturnsTheErrorWithBothInstances()
    {
        var json = await CallHealth();

        Assert.False((bool)json["ok"]!);
        Assert.Contains("Several instances", (string?)json["error"]);
    }

    [Fact]
    public async Task Ambiguous_StoredPreference_RoutesToThePreferredIde()
    {
        RepoConfig.SetPreferredIde(_solution, "VsCode");

        var json = await CallHealth();

        Assert.Equal("VsCode", (string?)json["ide"]);
    }

    [Fact]
    public async Task ExplicitIde_WinsOverStoredPreference()
    {
        RepoConfig.SetPreferredIde(_solution, "VsCode");

        var json = await CallHealth(ide: "VisualStudio");

        Assert.Equal("VisualStudio", (string?)json["ide"]);
    }

    [Fact]
    public async Task ExplicitInstancePid_WinsOverStoredPreference()
    {
        RepoConfig.SetPreferredIde(_solution, "VsCode");

        var json = await CallHealth(instancePid: System.Diagnostics.Process.GetCurrentProcess().Id);

        Assert.Equal("VisualStudio", (string?)json["ide"]);
    }

    [Fact]
    public async Task PreferenceNamingAnAbsentIde_StillReturnsTheError()
    {
        // Only the VS Code instance matches the preference, but the VS instance is also open. Two IDEs remain
        // after no narrowing is possible, so the router must not guess.
        var path = RepoConfig.PathFor(_solution);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{ \"preferredIde\": \"Unknown\" }");

        var json = await CallHealth();

        Assert.Contains("Several instances", (string?)json["error"]);
    }
}
