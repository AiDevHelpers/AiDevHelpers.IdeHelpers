using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using AiDevHelpers.IdeHelpers.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Core.Tests;

public class IdeInstanceRouterCancelTests
{
    [Fact]
    public async Task A_cancelled_call_is_not_reported_as_busy()
    {
        // The pipe accepts the client and never answers; the caller cancels after two seconds.
        var pid = System.Diagnostics.Process.GetCurrentProcess().Id;
        using var server = new NamedPipeServerStream(InstanceRegistry.PipeNameFor(pid), PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        _ = server.WaitForConnectionAsync();
        var manifest = new VsInstance(pid, InstanceRegistry.PipeNameFor(pid), @"C:\work\app.sln", System.DateTime.UtcNow, "VisualStudio", System.Array.Empty<string>());
        Directory.CreateDirectory(VsInstanceRegistry.Directory);
        File.WriteAllText(Path.Combine(VsInstanceRegistry.Directory, $"{pid}.json"), JsonConvert.SerializeObject(manifest));

        using var cancel = new CancellationTokenSource(System.TimeSpan.FromSeconds(2));
        var json = JObject.Parse(await IdeInstanceRouter.CallAsync("health", new { }, null, cancel.Token));

        Assert.False((bool)json["ok"]!);
        Assert.True(json["busy"] is null || !(bool)json["busy"]!, json.ToString());
    }
}
