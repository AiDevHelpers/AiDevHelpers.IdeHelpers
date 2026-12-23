using System;
using System.IO;
using Newtonsoft.Json;

namespace AiDevHelpers.IdeHelpers.Core;

/// <summary>
/// Writes one manifest per running Visual Studio instance to %ProgramData%\AiDevHelpers\vs-instances\&lt;pid&gt;.json
/// so MCP can discover instances and the solution each one has open. The shape is <see cref="VsInstance"/>,
/// read by <see cref="VsInstanceRegistry"/>.
/// </summary>
public static class InstanceRegistry
{
    /// <summary>The folder that holds one manifest per running instance: %ProgramData%\AiDevHelpers\vs-instances.</summary>
    public static string Directory =>
        Path.Combine(Environment.GetEnvironmentVariable("ProgramData") ?? @"C:\ProgramData", "AiDevHelpers", "vs-instances");

    /// <summary>The request pipe name for a Visual Studio process id.</summary>
    public static string PipeNameFor(int pid) => $"AiDevHelpers.VS.{pid}";

    /// <summary>Events pipe for the instance: pushes events to subscribed clients (see conformance/protocol.md).</summary>
    public static string EventPipeNameFor(int pid) => $"AiDevHelpers.VS.{pid}.events";

    /// <summary>Events pipe for a VS Code extension host, the same protocol as <see cref="EventPipeNameFor"/>.</summary>
    public static string VsCodeEventPipeNameFor(int pid) => $"AiDevHelpers.VsCode.{pid}.events";

    /// <summary>Writes this instance's manifest, atomically, with its open solution path.</summary>
    public static void Write(int pid, string? solutionPath, ChatCaller? caller = null)
    {
        var record = new VsInstance(pid, PipeNameFor(pid), solutionPath, DateTime.UtcNow, "VisualStudio", Array.Empty<string>(), caller);
        System.IO.Directory.CreateDirectory(Directory);

        var path = ManifestPath(pid);
        var tempPath = path + ".tmp";
        File.WriteAllText(tempPath, JsonConvert.SerializeObject(record, Formatting.Indented));
#if NETFRAMEWORK
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        File.Move(tempPath, path);
#else
        File.Move(tempPath, path, overwrite: true);
#endif
    }

    /// <summary>Deletes the manifest for the process id. A missing or locked file is ignored.</summary>
    public static void Remove(int pid)
    {
        try
        {
            File.Delete(ManifestPath(pid));
        }
        catch (IOException)
        {
            // Already gone or locked by a reader; the MCP side drops manifests whose pid is no longer running.
        }
    }

    private static string ManifestPath(int pid) => Path.Combine(Directory, $"{pid}.json");
}
