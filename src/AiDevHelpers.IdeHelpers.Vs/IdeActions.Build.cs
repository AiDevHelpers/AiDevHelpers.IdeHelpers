using AiDevHelpers.IdeHelpers.Engines;
using System.Text;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using System.Runtime.InteropServices;

using EnvDTE;
using EnvDTE80;

using static AiDevHelpers.IdeHelpers.Engines.ArgumentParsers;

namespace AiDevHelpers.IdeHelpers.Vs;

// Build, tests, output panes and configurations.
public sealed partial class IdeActions
{
    // Clean and publish run through the IDE's build, not a child process this bridge starts, so no process is
    // tracked here. Every pid is refused; only processes the bridge started may be killed.
    private object KillProcess(int pid) =>
        throw new InvalidOperationException(Strings.Format("ProcessNotStartedByBridge", pid));

    // Starts Test Explorer's run for the whole solution. Test Explorer refuses a run while discovery or an earlier run is still
    // going. That refusal is reported as data, not thrown, so the caller can wait on its own thread and try again.
    private object RunTests()
    {
        try
        {
            dte.ExecuteCommand("TestExplorer.RunAllTests");
            return new { command = "TestExplorer.RunAllTests", refused = false, hresult = 0 };
        }
        catch (System.Runtime.InteropServices.COMException ex)
        {
            return new { command = "TestExplorer.RunAllTests", refused = true, hresult = ex.HResult };
        }
    }

    private object Build()
    {
        dte.Solution.SolutionBuild.Build(WaitForBuildToFinish: true);
        var failed = dte.Solution.SolutionBuild.LastBuildInfo;
        return new { succeeded = failed == 0, failed_projects = failed };
    }

    // Reads the Error List, which holds the last build's errors and warnings.
    // vsBuildErrorLevel: 1 = error, 2 = warning (per EnvDTE); other levels are excluded.
    private object GetBuildDiagnostics(string severity)
    {
        var wanted = severity;
        var items = new List<object>();
        var errors = dte.ToolWindows.ErrorList.ErrorItems;
        for (var i = 1; i <= errors.Count; i++)
        {
            ErrorItem item = errors.Item(i);
            var kind = item.ErrorLevel switch
            {
                vsBuildErrorLevel.vsBuildErrorLevelHigh => "error",
                vsBuildErrorLevel.vsBuildErrorLevelMedium => "warning",
                _ => null,
            };

            if (kind is null || (!string.Equals(wanted, "all", StringComparison.OrdinalIgnoreCase) && !string.Equals(wanted, kind + "s", StringComparison.OrdinalIgnoreCase) && !string.Equals(wanted, kind, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            items.Add(new { severity = kind, file = item.FileName, line = item.Line, column = item.Column, message = item.Description });
        }

        return new { count = items.Count, diagnostics = items };
    }

    // Runs Visual Studio's default Code Cleanup profile on the active document. The command name was listed from a live VS 18.0
    // instance; "Edit.RunCodeCleanup" does not exist there and made this action fail with E_FAIL.
    private object CodeCleanup()
    {
        if (dte.ActiveDocument is null)
        {
            throw new InvalidOperationException(Strings.Get("NoActiveDocumentToCleanUp"));
        }

        dte.ExecuteCommand("EditorContextMenus.FileHealthIndicator.RunDefaultCodeCleanup");
        return new { document = dte.ActiveDocument.FullName };
    }

    private object GetOutput(string paneName, int maxLines, int? fromOffset = null, int maxChars = 20000, string? anchor = null)
    {
        foreach (OutputWindowPane pane in dte.ToolWindows.OutputWindow.OutputWindowPanes)
        {
            if (!string.Equals(pane.Name, paneName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var text = PaneText(pane);
            if (fromOffset is int offset)
            {
                var slice = OutputPaneSlice.Slice(text, offset, maxChars, anchor);
                return new { pane = pane.Name, text = slice.Text, nextOffset = slice.NextOffset, anchor = slice.Anchor, reset = slice.Reset };
            }

            var lines = text.Split('\n');
            var tail = lines.Skip(Math.Max(0, lines.Length - maxLines));
            return new { pane = pane.Name, lines = tail.Select(l => l.TrimEnd('\r')).ToList() };
        }

        throw new InvalidOperationException(Strings.Format("NoOutputPaneNamed", paneName));
    }

    private object ListOutputPanes()
    {
        var names = new List<string>();
        foreach (OutputWindowPane pane in dte.ToolWindows.OutputWindow.OutputWindowPanes)
        {
            names.Add(pane.Name);
        }

        return new { count = names.Count, panes = names };
    }

    private object SearchOutput(string paneName, string pattern)
    {
        var pane = FindOutputPane(paneName);
        var text = PaneText(pane);
        var regex = SearchPatterns.Build(pattern, matchCase: true, useRegex: true);
        var matches = text.Split('\n')
            .Select(l => l.TrimEnd('\r'))
            .Where(l => regex.IsMatch(l))
            .ToList();
        return new { pane = pane.Name, pattern, match_count = matches.Count, lines = matches };
    }

    private object ClearOutput(string paneName)
    {
        FindOutputPane(paneName).Clear();
        return new { pane = paneName, cleared = true };
    }

    // A pane that has never been written has no text document yet. That is an empty pane, not an error.
    private static string PaneText(OutputWindowPane pane)
    {
        try
        {
            var doc = pane.TextDocument;
            return doc.StartPoint.CreateEditPoint().GetText(doc.EndPoint);
        }
        catch (COMException)
        {
            return string.Empty;
        }
    }

    private OutputWindowPane FindOutputPane(string paneName)
    {
        foreach (OutputWindowPane pane in dte.ToolWindows.OutputWindow.OutputWindowPanes)
        {
            if (string.Equals(pane.Name, paneName, StringComparison.OrdinalIgnoreCase))
            {
                return pane;
            }
        }

        throw new InvalidOperationException(Strings.Format("NoOutputPaneNamed", paneName));
    }

    // Reads test.hotReload from this instance's settings.json (the "Enable Hot Reloaded test runs" option under
    // Tools > Options > Test). The instance folder is 18.0_<first 8 chars of instanceId>, where instanceId comes from
    // the instance's state.json in ProgramData, matched by installationPath.
    private object TestHotReloadState()
    {
        var settingsPath = InstanceSettingsPath();
        if (settingsPath is null)
        {
            throw new InvalidOperationException(Strings.Get("SettingsJsonNotFound"));
        }

        // Visual Studio leaves the option out of settings.json until it is set, and an unset option is off.
        var value = false;
        var doc = JObject.Parse(StripComments(File.ReadAllText(settingsPath)));
        if (doc["test.hotReload"] is JValue { Type: JTokenType.Boolean } prop)
        {
            value = (bool)prop;
        }

        return new { ide = "VisualStudio", enabled = value, setting = "test.hotReload", settingsPath };
    }

    private string? InstanceSettingsPath()
    {
        var devenv = dte.FileName;
        if (string.IsNullOrEmpty(devenv))
        {
            return null;
        }

        // devenv.exe sits in <install>\Common7\IDE.
        var install = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(devenv)));
        var instancesRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "VisualStudio", "Packages", "_Instances");
        if (install is null || !Directory.Exists(instancesRoot))
        {
            return null;
        }

        foreach (var dir in Directory.GetDirectories(instancesRoot))
        {
            var state = Path.Combine(dir, "state.json");
            if (!File.Exists(state))
            {
                continue;
            }

            var root = JObject.Parse(File.ReadAllText(state));
            if (!root.TryGetValue("installationPath", out var ip) || !string.Equals(((string?)ip)?.TrimEnd('\\'), install.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Some state.json files leave instanceId empty. The folder name is the instance id.
            var instanceId = (string?)root["instanceId"];
            if (string.IsNullOrEmpty(instanceId))
            {
                instanceId = Path.GetFileName(dir);
            }

            if (instanceId is not { Length: >= 8 })
            {
                continue;
            }

            var candidate = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "VisualStudio", "18.0_" + instanceId.Substring(0, 8), "settings.json");
            return File.Exists(candidate) ? candidate : null;
        }

        return null;
    }

    // settings.json starts with a /* */ comment. Newtonsoft accepts comments, but the strip keeps the parse independent of that setting.
    private static string StripComments(string text)
    {
        var start = text.IndexOf("/*", StringComparison.Ordinal);
        if (start < 0)
        {
            return text;
        }

        var end = text.IndexOf("*/", start, StringComparison.Ordinal);
        return end < 0 ? text : text.Remove(start, end + 2 - start);
    }

    private object ListConfigurations()
    {
        var configurations = dte.Solution.SolutionBuild.SolutionConfigurations;
        var names = new List<string>();
        for (var i = 1; i <= configurations.Count; i++)
        {
            names.Add(configurations.Item(i).Name);
        }

        return new { active = dte.Solution.SolutionBuild.ActiveConfiguration?.Name, configurations = names };
    }

    private object SetConfiguration(string name)
    {
        var configurations = dte.Solution.SolutionBuild.SolutionConfigurations;
        for (var i = 1; i <= configurations.Count; i++)
        {
            var configuration = configurations.Item(i);
            if (string.Equals(configuration.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                configuration.Activate();
                return new { active = dte.Solution.SolutionBuild.ActiveConfiguration?.Name };
            }
        }

        throw new ArgumentException(Strings.Format("NoSolutionConfiguration", name));
    }

    private object Clean()
    {
        dte.Solution.SolutionBuild.Clean(true);
        var failed = dte.Solution.SolutionBuild.LastBuildInfo;
        return new { succeeded = failed == 0, configuration = dte.Solution.SolutionBuild.ActiveConfiguration?.Name };
    }

    // Publishes the startup project through the IDE's publish command. The command name is not verified against a live IDE.
    private object Publish()
    {
        dte.ExecuteCommand("Build.PublishSelection");
        return new { command = "Build.PublishSelection", configuration = dte.Solution.SolutionBuild.ActiveConfiguration?.Name };
    }

    // Saves every document, then reports any that are still unsaved. The MCP kills the instance only when safe is true.
    private object PrepareKill()
    {
        dte.ExecuteCommand("File.SaveAll");

        var documents = dte.Documents;
        var unsaved = new List<string>();
        for (var i = 1; i <= documents.Count; i++)
        {
            var doc = documents.Item(i);
            if (!doc.Saved)
            {
                unsaved.Add(doc.FullName);
            }
        }

        return new { safe = unsaved.Count == 0, unsaved };
    }
}
