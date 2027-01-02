using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AiDevHelpers.IdeHelpers.Core;

/// <summary>The chat that made a call: its id (stable for one MCP session), title, worktree and git branch. Null when unknown.</summary>
public sealed record ChatCaller(string Id, string? Title, string? Worktree, string? Branch, DateTime? SeenUtc = null);

/// <summary>Keeps a caller only while it is recent: a chat that has not called for 60 seconds is no longer shown.</summary>
public static class CallerRecency
{
    /// <summary>How long a caller stays after its last call.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(60);

    /// <summary>The caller when it was seen within <see cref="Window"/> of <paramref name="nowUtc"/>; otherwise null.</summary>
    public static ChatCaller? Current(ChatCaller? caller, DateTime nowUtc) =>
        caller?.SeenUtc is { } seen && nowUtc - seen <= Window ? caller : null;
}

/// <summary>
/// Routes a common IDE action to the right running IDE instance and reports which instance answered.
/// Visual Studio instances are reached over their per-process named pipe (AiDevHelpers.VS.&lt;pid&gt;).
/// </summary>
public static class IdeInstanceRouter
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(75); // longer than PlanRunner.DefaultTimeout

    /// <summary>
    /// Runs <paramref name="action"/> on the instance whose solution matches <paramref name="solutionPath"/>.
    /// With no solution given, the single running instance is used; several instances is an error.
    /// Returns a JSON object that always includes <c>ide</c>, <c>instance_pid</c>, and <c>solution_path</c>.
    /// </summary>
    public static async Task<string> CallAsync(string action, object args, string? solutionPath, CancellationToken ct, string? ide = null, int? instancePid = null, ChatCaller? caller = null)
    {
        // Edit actions for a VS Code solution go to its Roslyn helper; everything else keeps the bridge path below.
        var route = RoslynRouting.DecideAcross(action, ide, solutionPath, FileArguments(args), RoslynHelperRegistry.FindForSolution);
        if (route.Kind == RoslynRouteKind.NoHelper)
        {
            return JsonConvert.SerializeObject(new { ide = "VsCode", solution_path = solutionPath, ok = false, error = route.Error });
        }

        if (route.Kind == RoslynRouteKind.Helper && route.Helper is { } helper)
        {
            var helperTarget = new VsInstance(helper.Pid, helper.PipeName, helper.SolutionPath, DateTime.UtcNow, "VsCode", Array.Empty<string>());
            return await SendAsync(helperTarget, action, args, ct, caller);
        }

        var instances = VsInstanceRegistry.ListRunning();
        if (!string.IsNullOrWhiteSpace(ide))
        {
            // Only instances of the requested IDE ("VisualStudio" or "VsCode") are candidates.
            instances = instances.Where(i => string.Equals(i.Ide, ide, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        if (instancePid is int pid)
        {
            instances = instances.Where(i => i.Pid == pid).ToList();
            if (instances.Count == 0)
            {
                return Error($"No running IDE instance has process id {pid}.", VsInstanceRegistry.ListRunning());
            }
        }

        VsInstance? target;
        if (!string.IsNullOrWhiteSpace(solutionPath))
        {
            var matches = instances.Where(i => SolutionMatch.Matches(i.SolutionPath, solutionPath)).ToList();
            if (matches.Count == 0)
            {
                return Error($"No open Visual Studio instance has '{solutionPath}' open.", instances);
            }

            if (matches.Count > 1 && instancePid is null)
            {
                // The stored preference only breaks this tie. An explicit ide or instancePid has already decided.
                var preferred = string.IsNullOrWhiteSpace(ide) && solutionPath is not null ? RepoConfig.PreferredIde(solutionPath) : null;
                var narrowed = preferred is null
                    ? matches
                    : matches.Where(i => string.Equals(i.Ide, preferred, StringComparison.OrdinalIgnoreCase)).ToList();
                if (narrowed.Count != 1)
                {
                    return Error("Several instances have this solution open; pass instancePid to choose one.", matches);
                }

                matches = narrowed;
            }

            target = matches[0];
        }
        else if (instances.Count == 0)
        {
            return Error(string.IsNullOrWhiteSpace(ide) ? "No Visual Studio instance is running with a solution open." : $"No {ide} instance is running.", instances);
        }
        else if (instances.Count > 1)
        {
            return Error("Several Visual Studio instances are open; pass solutionPath to choose one.", instances);
        }
        else
        {
            target = instances[0];
        }

        return await SendAsync(target, action, args, ct, caller);
    }

    /// <summary>The <c>file</c> argument of an action, when it has one; the routing reads its project's framework.</summary>
    private static List<string> FileArguments(object args)
    {
        var files = new List<string>();
        var element = JToken.FromObject(args);
        if (element is not JObject)
        {
            return files;
        }

        foreach (var key in new[] { "file", "anchorFile", "methodFile", "testFile", "targetFile" })
        {
            if (element[key] is JValue { Type: JTokenType.String } value && (string?)value is { } path)
            {
                files.Add(path);
            }
        }

        // Caller edits name the files whose call sites change, so they count toward the framework too.
        if (element["callerEdits"] is JArray edits)
        {
            foreach (var edit in edits.Children())
            {
                if (edit["file"] is JValue { Type: JTokenType.String } path && (string?)path is { } callerFile)
                {
                    files.Add(callerFile);
                }
            }
        }

        return files;
    }

    /// <summary>JSON for <c>IdeListInstances</c>: every running instance with its solution.</summary>
    public static string ListInstances()
    {
        var instances = VsInstanceRegistry.ListRunning();
        return JsonConvert.SerializeObject(new
        {
            count = instances.Count,
            instances = instances.Select(Describe),
            // Launched but the bridge has not answered yet: listed so a caller can see it is still starting.
            starting = StartingInstances.List(),
        });
    }

    /// <summary>The one request line sent to an instance: action, args, and the caller when one is known.</summary>
    public static string BuildRequestLine(string action, object args, ChatCaller? caller)
    {
        if (caller is null)
        {
            return JsonConvert.SerializeObject(new { action, args });
        }

        return JsonConvert.SerializeObject(new
        {
            action,
            args,
            caller = new { id = caller.Id, title = caller.Title, worktree = caller.Worktree, branch = caller.Branch },
        });
    }

    // One request line out, one reply line back. Both steps can block on a silent server, so the caller races this.
    private static async Task<string?> ExchangeAsync(NamedPipeClientStream pipe, string request)
    {
        using var writer = new StreamWriter(pipe, new UTF8Encoding(false), bufferSize: 1024, leaveOpen: true) { AutoFlush = true };
        using var reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
        await writer.WriteLineAsync(request);
        return await reader.ReadLineAsync();
    }

    private static async Task<string> SendAsync(
        VsInstance target,
        string action,
        object args,
        CancellationToken ct,
        ChatCaller? caller = null)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", target.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            // ConnectAsync does not reliably honor its token, so race it against the timeout.
            var connecting = pipe.ConnectAsync();
            var connected = await Task.WhenAny(connecting, Task.Delay(ConnectTimeout, ct));
            if (connected != connecting)
            {
                throw new TimeoutException("The IDE instance did not accept the connection in time.");
            }

            await connecting;

            // The write can block on a pipe whose server never reads, so the write and the read share one timeout.
            // On timeout the pipe is disposed, which aborts a stuck write.
            var exchange = ExchangeAsync(pipe, BuildRequestLine(action, args, caller));
            var finished = await Task.WhenAny(exchange, Task.Delay(ReplyTimeout, ct));
            if (finished != exchange)
            {
                pipe.Dispose();
                throw new TimeoutException("No reply from the IDE within the timeout.");
            }
            var line = await exchange;

            var reply = JObject.Parse(line ?? "{}");
            var ok = reply["ok"] is JValue { Type: JTokenType.Boolean } okProp && (bool)okProp;

            return JsonConvert.SerializeObject(new
            {
                ide = target.Ide,
                instance_pid = target.Pid,
                solution_path = target.SolutionPath,
                ok,
                result = ok && reply["result"] is { } r ? r.DeepClone() : null,
                error = !ok && reply["error"] is JValue { Type: JTokenType.String } e ? (string?)e : null,
            });
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or Newtonsoft.Json.JsonException or OperationCanceledException or UnauthorizedAccessException or ObjectDisposedException)
        {
            var reason = ex is UnauthorizedAccessException
                ? "the instance's pipe refused this client (often a process running at a different elevation)"
                : ex is TimeoutException
                    ? $"unresponsive, it did not answer in time ({ex.Message})"
                    : ex.Message;
            // A timeout means the process is still there but not answering (hung or stalled), not that it is gone.
            var busy = ex is TimeoutException;
            return JsonConvert.SerializeObject(new
            {
                ide = target.Ide,
                instance_pid = target.Pid,
                solution_path = target.SolutionPath,
                ok = false,
                busy,
                error = $"Could not reach Visual Studio instance {target.Pid}: {reason}",
                hint = busy
                    ? "The instance is running but not answering. Check ide_bridge_health; if it stays silent, relaunch it with ide_launch_instance (relaunchElevated when the solution needs it) after the user agrees."
                    : null,
            });
        }
    }

    private static string Error(string message, IReadOnlyList<VsInstance> instances) =>
        JsonConvert.SerializeObject(new
        {
            ok = false,
            error = message,
            instances = instances.Select(Describe),
        });

    // git_branch and git_worktree come from the solution's files (no git process). Null when the solution is not in a checkout
    // or HEAD is detached.
    private static object Describe(VsInstance i) => new
    {
        ide = i.Ide,
        pid = i.Pid,
        solution_path = i.SolutionPath,
        updated_utc = i.UpdatedUtc,
        git_branch = GitWorktree.BranchFor(i.SolutionPath ?? string.Empty),
        git_worktree = GitWorktree.RootFor(i.SolutionPath ?? string.Empty),
        caller = CallerRecency.Current(i.Caller, DateTime.UtcNow) is { } c ? (object)new { id = c.Id, title = c.Title, worktree = c.Worktree, branch = c.Branch } : null,
    };

}
