using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AiDevHelpers.IdeHelpers.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Core.Tests;

/// <summary>Tests that change ProgramData run one at a time, so they do not see each other's manifests.</summary>
[Collection("ProgramData")]
public sealed class IdeInstanceRouterTests : IDisposable
{
    private readonly string _root;
    private readonly string? _previousProgramData;

    public IdeInstanceRouterTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "aidevhelpers-ide-bridge-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _previousProgramData = Environment.GetEnvironmentVariable("ProgramData");
        Environment.SetEnvironmentVariable("ProgramData", _root);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("ProgramData", _previousProgramData);
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Left in the temp folder; nothing else reads it.
        }
    }

    [Fact]
    public void ListInstances_NoManifests_ReportsZero()
    {
        var json = JObject.Parse(IdeInstanceRouter.ListInstances());

        Assert.Equal(0, (int)json["count"]!);
    }

    [Fact]
    public async Task CallAsync_NoRunningInstance_ReturnsNotOk()
    {
        var json = JObject.Parse(await IdeInstanceRouter.CallAsync("health", new { }, null, CancellationToken.None));

        Assert.False((bool)json["ok"]!);
        Assert.Contains("No Visual Studio instance", (string?)json["error"]);
    }

    [Fact]
    public async Task CallAsync_InstanceWithNoPipe_ReportsUnreachableWithItsPid()
    {
        // This test process is a running pid, but no bridge listens on its pipe.
        var pid = System.Diagnostics.Process.GetCurrentProcess().Id;
        var manifest = new VsInstance(pid, InstanceRegistry.PipeNameFor(pid), @"C:\work\app.sln", DateTime.UtcNow, "VisualStudio", Array.Empty<string>());
        Directory.CreateDirectory(VsInstanceRegistry.Directory);
        File.WriteAllText(Path.Combine(VsInstanceRegistry.Directory, $"{pid}.json"), JsonConvert.SerializeObject(manifest));

        var json = JObject.Parse(await IdeInstanceRouter.CallAsync("health", new { }, null, CancellationToken.None));

        Assert.False((bool)json["ok"]!);
        Assert.Equal(pid, (int)json["instance_pid"]!);
        Assert.Equal("VisualStudio", (string?)json["ide"]);
    }

    [Fact]
    public async Task CallAsync_SilentInstance_RepliesWithAnErrorInsteadOfHanging()
    {
        // The pipe accepts the client and never reads or writes. Before the fix the call never returned.
        var pid = System.Diagnostics.Process.GetCurrentProcess().Id;
        using var server = new System.IO.Pipes.NamedPipeServerStream(InstanceRegistry.PipeNameFor(pid), System.IO.Pipes.PipeDirection.InOut, 1,
            System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous);
        _ = server.WaitForConnectionAsync();
        var manifest = new VsInstance(pid, InstanceRegistry.PipeNameFor(pid), @"C:\work\app.sln", DateTime.UtcNow, "VisualStudio", Array.Empty<string>());
        Directory.CreateDirectory(VsInstanceRegistry.Directory);
        File.WriteAllText(Path.Combine(VsInstanceRegistry.Directory, $"{pid}.json"), JsonConvert.SerializeObject(manifest));

        var call = IdeInstanceRouter.CallAsync("health", new { }, null, CancellationToken.None);
        var finished = await Task.WhenAny(call, Task.Delay(TimeSpan.FromSeconds(90)));

        Assert.Same(call, finished);
        var json = JObject.Parse(await call);
        Assert.False((bool)json["ok"]!);
        // Either error is correct: the pipe refuses the connect (a race with the test's own server), or the
        // connect succeeds and no reply comes. The point of the test is that the call returns an error.
        var error = (string?)json["error"] ?? string.Empty;
        Assert.True(error.Contains("No reply") || error.Contains("Could not reach"), error);
    }

    [Fact]
    public void BuildRequestLine_WithCaller_CarriesTheFourCallerFields()
    {
        var caller = new ChatCaller("chat-1", "Fix tray", @"F:\wt\a", "feat/a");

        var json = JObject.Parse(IdeInstanceRouter.BuildRequestLine("health", new { }, caller));

        Assert.Equal("health", (string?)json["action"]);
        Assert.Equal("chat-1", (string?)json["caller"]!["id"]);
        Assert.Equal("Fix tray", (string?)json["caller"]!["title"]);
        Assert.Equal(@"F:\wt\a", (string?)json["caller"]!["worktree"]);
        Assert.Equal("feat/a", (string?)json["caller"]!["branch"]);
    }

    [Fact]
    public void BuildRequestLine_WithoutCaller_OmitsTheCallerKey()
    {
        var json = JObject.Parse(IdeInstanceRouter.BuildRequestLine("health", new { }, null));

        Assert.Null(json["caller"]);
    }

    [Fact]
    public void Write_PutsTheLatestCallerOnTheRegistryRecord()
    {
        InstanceRegistry.Write(4242, @"C:\s.sln", new ChatCaller("chat-a", "A", null, null, DateTime.UtcNow));
        InstanceRegistry.Write(4242, @"C:\s.sln", new ChatCaller("chat-b", "B", @"F:\wt\b", "feat/b", DateTime.UtcNow));

        var record = JObject.Parse(File.ReadAllText(Path.Combine(InstanceRegistry.Directory, "4242.json")));

        Assert.Equal("chat-b", (string?)record["Caller"]!["Id"]);
    }
}
