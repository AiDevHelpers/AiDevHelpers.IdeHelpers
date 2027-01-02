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

/// <summary>
/// Implements the common IDE actions over the EnvDTE automation object. Must run on the Visual Studio UI thread.
/// Every action returns a result object or throws; <see cref="BridgeServer"/> turns exceptions into an error reply.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "VSTHRD010:Invoke main-thread members",
    Justification = "Every entry point runs on the UI thread: BridgePackage switches to it before calling Invoke, and Invoke asserts it with ThreadHelper.ThrowIfNotOnUIThread.")]
public sealed partial class IdeActions(DTE2 dte)
{
    // Watch expressions for this instance. Kept here (not in the Watch window) and evaluated on read.
    private readonly List<string> _watches = [];

    /// <summary>True (default) answers the IDE's dialogs with its defaults during each action. Set by the MCP server's "configure" action.</summary>
    public bool AutoDismissDialogs { get; set; } = true;

    // How an async action reaches the UI thread. Tests replace it: there is no UI thread outside Visual Studio.
    internal Func<Func<Task<object>>, Task<object>> OnUiThread { get; set; } = OnUiThreadAsync;

    /// <summary>
    /// The actions that must not block the UI thread: package and extension installs, long searches, and every edit plan. Call it first, from any
    /// thread. Returns null for every other action, which the caller then runs through <see cref="Invoke" /> on the UI thread.
    /// </summary>
    public Task<object>? TryInvokeAsync(string action, JToken args) => action switch
    {
        "packageUpdate" => new PackageActions(dte).UpdateAsync(args),
        "extensionInstall" => new ExtensionActions().InstallAsync(args),
        // Read-only lookup over the file's bytes on disk: it does not need the UI thread.
        "findSymbol" => Task.Run<object>(() =>
        {
            using var timeout = new System.Threading.CancellationTokenSource(FindSymbolReply.DefaultTimeout);
            return FindSymbolReply.Build(
                File.ReadAllBytes(RequireString(args, "file")),
                RequireString(args, "name"),
                OptionalInt(args, "line"),
                OptionalInt(args, "column"),
                OptionalString(args, "kind"),
                OptionalString(args, "containingType"),
                timeout.Token);
        }),
        "renameSymbol" => OnUiThread(() => CodeModelActions.RenameSymbolAsync(
            RequireString(args, "file"),
            RequireInt(args, "line"),
            OptionalInt(args, "column") ?? 1,
            RequireString(args, "newName"),
            OptionalBool(args, "confirm") == true,
            Quietly)),
        "semanticReferences" => OnUiThread(() => CodeModelActions.SemanticReferencesAsync(
            RequireString(args, "file"), RequireInt(args, "line"), OptionalInt(args, "column") ?? 1)),
        "listUnused" => OnUiThread(() => CodeModelActions.ListUnusedAsync(OptionalString(args, "project"), OptionalBool(args, "includePublic") == true)),
        "findInFiles" => OnUiThread(() => FindInFilesAsync(
            RequireString(args, "pattern"),
            OptionalBool(args, "matchCase") == true,
            OptionalBool(args, "useRegex") == true,
            OptionalString(args, "scope") ?? "solution",
            OptionalString(args, "project"))),
        _ => PlanActions.Find(action) is { } plan ? OnUiThread(() => PlanActions.RunAsync(plan, args, Quietly)) : null,
    };

    // Starts on the UI thread without blocking it: the join factory brings each continuation back to it.
    private static Task<object> OnUiThreadAsync(Func<Task<object>> run) =>
        Microsoft.VisualStudio.Shell.ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
        {
            await Microsoft.VisualStudio.Shell.ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            return await run().ConfigureAwait(true);
        }).Task;

    public object Invoke(string action, JToken args)
    {
        // Callers switch to the UI thread first (BridgePackage); this asserts it at runtime.
        Microsoft.VisualStudio.Shell.ThreadHelper.ThrowIfNotOnUIThread();

        object? result = null;
        Quietly(() => result = InvokeOnUiThread(action, args));
        return result!;
    }

    // Modal prompts (line endings, reload, save) would freeze the UI thread and the bridge with it. Suppressing UI for the
    // duration of one step lets the IDE answer with its defaults instead of waiting. Restored afterwards.
    private void Quietly(Action run)
    {
        if (!AutoDismissDialogs)
        {
            run();
            return;
        }

        var previous = dte.SuppressUI;
        dte.SuppressUI = true;
        try
        {
            run();
        }
        finally
        {
            dte.SuppressUI = previous;
        }
    }

    private object InvokeOnUiThread(string action, JToken args) => (action switch
    {
        "status" => new { solution_path = NullIfEmpty(dte.Solution?.FullName ?? "") },
        "setStartupProject" => SetStartupProject(RequireString(args, "project")),
        "startDebugging" => StartDebugging(),
        "stopDebugging" => StopDebugging(),
        "runTests" => RunTests(),
        "formatDocument" => FormatDocument(),
        "formatSolution" => FormatSolution(),
        "build" => Build(),
        "getBuildDiagnostics" => GetBuildDiagnostics(OptionalString(args, "severity") ?? "all"),
        "codeCleanup" => CodeCleanup(),
        "getOutput" => GetOutput(OptionalString(args, "pane") ?? "Build", OptionalInt(args, "maxLines") ?? 200, OptionalInt(args, "fromOffset"), OptionalInt(args, "maxChars") ?? 20000, OptionalString(args, "anchor")),
        "listOutputPanes" => ListOutputPanes(),
        "searchOutput" => SearchOutput(OptionalString(args, "pane") ?? "Build", RequireString(args, "pattern")),
        "clearOutput" => ClearOutput(OptionalString(args, "pane") ?? "Build"),
        "outputWrite" => OutputChannelActions.Write(RequireString(args, "channel"), RequireString(args, "text")),
        "getLocals" => GetLocals(OptionalInt(args, "maxItems") ?? 100),
        "openSolution" => OpenSolution(RequireString(args, "solutionPath")),
        "newSolution" => NewSolution(RequireString(args, "solutionPath")),
        "testHotReloadState" => TestHotReloadState(),
        "openDocument" => OpenDocument(RequireString(args, "file"), OptionalInt(args, "line")),
        "goToDefinition" => RunAtCaret(RequireString(args, "file"), RequireInt(args, "line"), OptionalInt(args, "column") ?? 1, "Edit.GoToDefinition"),
        "findAllReferences" => RunAtCaret(RequireString(args, "file"), RequireInt(args, "line"), OptionalInt(args, "column") ?? 1, "Edit.FindAllReferences"),
        "bookmarkList" => BookmarkActions.List(dte),
        "bookmarkGet" => BookmarkActions.Get(RequireString(args, "id")),
        "bookmarkSet" => BookmarkActions.Set(dte, RequireString(args, "file"), RequireInt(args, "line")),
        "bookmarkRemove" => BookmarkActions.Remove(RequireString(args, "id")),
        "setBreakpoint" => SetBreakpoint(RequireString(args, "file"), RequireInt(args, "line")),
        "removeBreakpoint" => RemoveBreakpoint(RequireString(args, "file"), RequireInt(args, "line")),
        "listBreakpoints" => ListBreakpoints(),
        "step" => Step(RequireString(args, "mode")),
        "debugState" => DebugState(),
        "evaluate" => Evaluate(RequireString(args, "expression")),
        "addWatch" => AddWatch(RequireString(args, "expression")),
        "removeWatch" => RemoveWatch(RequireString(args, "expression")),
        "listWatches" => ListWatches(),
        "listConfigurations" => ListConfigurations(),
        "setConfiguration" => SetConfiguration(RequireString(args, "configuration")),
        "clean" => Clean(),
        "publish" => Publish(),
        "prepareKill" => PrepareKill(),
        "killProcess" => KillProcess(RequireInt(args, "pid")),
        "listProcesses" => ListProcesses(),
        "listItemTemplates" => ListItemTemplates(OptionalString(args, "filter"), OptionalString(args, "language"), OptionalInt(args, "limit")),
        "listDebuggedProcesses" => ListDebuggedProcesses(),
        "listThreads" => ListThreads(),
        "listExceptions" => ListExceptions(OptionalString(args, "group")),
        "listStackFrames" => ListStackFrames(),
        "replaceInFile" => ReplaceInFile(args),
        "replaceInFiles" => ReplaceInFiles(
            RequireString(args, "pattern"),
            RequireString(args, "replacement"),
            OptionalBool(args, "matchCase") == true,
            OptionalBool(args, "useRegex") == true,
            OptionalString(args, "scope") ?? "solution",
            OptionalString(args, "project"),
            OptionalBool(args, "confirm") == true),
        "listDocuments" => ListDocuments(),
        "listProjects" => ListProjects(),
        "dirtyDocuments" => DirtyDocuments(OptionalBool(args, "includeLarge") == true),
        "saveDocument" => SaveDocument(RequireString(args, "file"), OptionalBool(args, "confirm") == true),
        "closeDocument" => CloseDocument(RequireString(args, "file"), OptionalBool(args, "discardChanges") == true, OptionalBool(args, "confirm") == true),
        "undoGroup" => UndoGroup(RequireString(args, "name"), args, OptionalBool(args, "confirm") == true),
        "listCodeElements" => CodeModelActions.ListCodeElements(RequireString(args, "file")),
        "symbolKeys" => CodeModelActions.SymbolKeys(RequireStringArray(args, "files")),
        "completeAt" => CodeModelActions.CompleteAt(RequireString(args, "file"), RequireInt(args, "line"), OptionalInt(args, "column") ?? 1, OptionalInt(args, "limit") ?? 50),
        "semanticDefinition" => CodeModelActions.SemanticDefinition(RequireString(args, "file"), RequireInt(args, "line"), OptionalInt(args, "column") ?? 1),
        "checkDocs" => CodeModelActions.CheckDocs(RequireString(args, "file")),
        "listCodeActions" => CodeModelActions.ListCodeActions(RequireString(args, "file"), RequireInt(args, "line")),
        "projectProperties" => ProjectProperties(RequireString(args, "project"), RequireStringArray(args, "names")),
        "addProjectItem" => AddProjectItem(
            RequireString(args, "project"),
            RequireString(args, "file"),
            RequireString(args, "mode"),
            OptionalString(args, "template"),
            OptionalBool(args, "confirm") == true),
        "removeProjectItem" => RemoveProjectItem(RequireString(args, "project"), RequireString(args, "file"), OptionalBool(args, "confirm") == true),
        "closeSolution" => CloseSolution(OptionalBool(args, "saveFirst") == true, OptionalBool(args, "confirm") == true),
        "quitInstance" => QuitInstance(OptionalBool(args, "confirm") == true),
        "listTasks" => ListTasks(),
        "addTask" => TaskListActions.AddTask(
            RequireString(args, "text"),
            OptionalString(args, "file"),
            OptionalInt(args, "line"),
            OptionalString(args, "category") ?? "Message",
            OptionalBool(args, "confirm") == true),
        "clearTasks" => TaskListActions.ClearTasks(OptionalBool(args, "confirm") == true),
        "setStatus" => ShellActions.SetStatus(OptionalString(args, "text") ?? string.Empty, OptionalBool(args, "confirm") == true),
        "writeActivityLog" => ShellActions.WriteActivityLog(
            RequireString(args, "level"),
            RequireString(args, "source"),
            RequireString(args, "message"),
            OptionalBool(args, "confirm") == true),
        "getSetting" => ShellActions.GetSetting(RequireString(args, "key")),
        "showInfoBar" => ShellActions.ShowInfoBar(RequireString(args, "text"), InfoBarLabels(args), OptionalBool(args, "confirm") == true),
        "setBreakpointCondition" => SetBreakpointCondition(
            RequireString(args, "file"),
            RequireInt(args, "line"),
            OptionalString(args, "condition"),
            OptionalString(args, "hitCountType"),
            OptionalInt(args, "hitCount"),
            OptionalBool(args, "confirm") == true),
        "enableBreakpoint" => SetBreakpointEnabled(RequireString(args, "file"), RequireInt(args, "line"), true, OptionalBool(args, "confirm") == true),
        "disableBreakpoint" => SetBreakpointEnabled(RequireString(args, "file"), RequireInt(args, "line"), false, OptionalBool(args, "confirm") == true),
        "attachProcess" => AttachProcess(RequireInt(args, "pid"), OptionalBool(args, "confirm") == true),
        "detachAll" => DetachAll(OptionalBool(args, "confirm") == true),
        "setExceptionBreak" => SetExceptionBreak(
            RequireString(args, "group"),
            RequireString(args, "name"),
            OptionalBool(args, "breakWhenThrown"),
            OptionalBool(args, "breakWhenUserUnhandled"),
            OptionalBool(args, "confirm") == true),
        _ => throw new NotSupportedException(Strings.Format("UnknownAction", action)),
    })!;

    private static bool SameFile(string? a, string b) =>
        !string.IsNullOrEmpty(a) && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    // ---- Phase 2: search, documents, undo groups, code elements ----
    //
    // Search is done in managed code over the files on disk, not through Find2. Find2 exposes no results collection, and
    // driving it changes the global find state the user sees. The managed search is read-only and bounded.

    private const int MaxSearchMatches = 500;

    private const string SolutionFolderKind = "{66A26720-8FB5-11D2-AA7E-00C04F688DDE}";

    // Labels of the info bar buttons: the actions argument is an array of { "label": "..." } objects.
    private static IReadOnlyList<string> InfoBarLabels(JToken args)
    {
        var labels = new List<string>();
        if (ArgumentParsers.Property(args, "actions") is not JArray array)
        {
            return labels;
        }

        foreach (var action in array.Children())
        {
            labels.Add(RequireString(action, "label"));
        }

        return labels;
    }

    private static IReadOnlyList<string> RequireStringArray(JToken args, string name)
    {
        if (ArgumentParsers.Property(args, name) is not JArray array)
        {
            throw new ArgumentException(Strings.Format("MissingStringArgument", name));
        }

        var values = new List<string>();
        foreach (var element in array.Children())
        {
            values.Add((string?)element ?? throw new ArgumentException(Strings.Format("MissingStringArgument", name)));
        }

        return values;
    }

    // Read-only view of the Task List window. Adding or clearing tasks needs a registered task provider (unit 4.2, not here).
    private object ListTasks()
    {
        var list = new List<object>();
        foreach (TaskItem task in dte.ToolWindows.TaskList.TaskItems)
        {
            list.Add(new { category = task.Category.ToString(), text = task.Description, file = task.FileName, line = task.Line });
        }

        return new { tasks = list };
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
}
