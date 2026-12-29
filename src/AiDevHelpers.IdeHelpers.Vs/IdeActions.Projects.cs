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

// Solution, projects and project items.
public sealed partial class IdeActions
{
    private object OpenSolution(string solutionPath)
    {
        if (!File.Exists(solutionPath))
        {
            throw new FileNotFoundException(Strings.Get("SolutionFileNotFound"), solutionPath);
        }

        dte.Solution.Open(solutionPath);
        return new { solution_path = solutionPath, opened = true };
    }

    // Creates a solution in an instance: DTE makes it and SaveAs writes the file. The result says whether the file exists, so a
    // DTE that writes only .sln shows up as an error here rather than a false success.
    private object NewSolution(string solutionPath)
    {
        if (!Path.IsPathRooted(solutionPath))
        {
            throw new ArgumentException(Strings.Get("SolutionPathNotAbsolute"), nameof(solutionPath));
        }

        var full = Path.GetFullPath(solutionPath);
        var ext = Path.GetExtension(full).ToLowerInvariant();
        if (ext != ".slnx" && ext != ".sln")
        {
            throw new ArgumentException(Strings.Get("SolutionPathBadExtension"), nameof(solutionPath));
        }

        if (File.Exists(full))
        {
            throw new IOException(Strings.Format("SolutionFileExists", full));
        }

        var folder = Path.GetDirectoryName(full)!;
        Directory.CreateDirectory(folder);
        dte.Solution.Create(folder, Path.GetFileNameWithoutExtension(full));
        dte.Solution.SaveAs(full);
        var written = File.Exists(full);
        return new { solution_path = full, created = written, dte_wrote_file = written };
    }

    private Project? FindProject(string name)
    {
        foreach (Project project in dte.Solution.Projects)
        {
            // Some solution folders and unloaded projects refuse the walk (E_INVALIDARG). Skip them; a name that is
            // really missing then returns null, and the caller reports "no project named".
            Project? found;
            try
            {
                found = FindInProject(project, name);
            }
            catch (COMException)
            {
                continue;
            }

            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    // Walks solution folders recursively so projects nested in folders can be targeted.
    private static Project? FindInProject(Project project, string name)
    {
        if (string.Equals(project.Name, name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(project.UniqueName, name, StringComparison.OrdinalIgnoreCase))
        {
            return project;
        }

        foreach (Project child in Subprojects(project))
        {
            var found = FindInProject(child, name);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static IEnumerable<Project> Subprojects(Project folder)
    {
        foreach (ProjectItem item in folder.ProjectItems)
        {
            if (item.SubProject is Project sub)
            {
                yield return sub;
            }
        }
    }

    // Process lists for the debugger. Read-only: nothing is attached or detached here.
    // Item templates this Visual Studio offers in Add New Item: its shipped and extension templates (ItemTemplatesCache,
    // ItemTemplates), those the user's instance data folders cache, and the user's own under Documents. Each path can be
    // passed as the template of addProjectItem in mode fromNew.
    private object ListItemTemplates(string? filter, string? language, int? limit)
    {
        var max = Math.Min(Math.Max(limit ?? 200, 1), 1000);
        var ide = Path.GetDirectoryName(dte.FullName) ?? string.Empty;
        var roots = new List<string> { Path.Combine(ide, "ItemTemplatesCache"), Path.Combine(ide, "ItemTemplates") };
        roots.AddRange(MatchingFolders(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "VisualStudio"),
            "*", "ItemTemplatesCache"));
        roots.AddRange(MatchingFolders(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Visual Studio*", Path.Combine("Templates", "ItemTemplates")));

        var found = ItemTemplateFinder.Find(roots, filter, language, max);
        return new
        {
            count = found.Templates.Count,
            truncated = found.Truncated,
            templates = found.Templates.Select(t => new { name = t.Name, description = t.Description, language = t.Language, category = t.Category, path = t.Path }).ToList(),
        };
    }

    // <parent>\<match>\<suffix> for every folder under parent that matches the pattern and has the suffix folder.
    private static IEnumerable<string> MatchingFolders(string parent, string pattern, string suffix)
    {
        if (!Directory.Exists(parent))
        {
            yield break;
        }

        string[] matches;
        try
        {
            matches = Directory.GetDirectories(parent, pattern);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (var match in matches)
        {
            var folder = Path.Combine(match, suffix);
            if (Directory.Exists(folder))
            {
                yield return folder;
            }
        }
    }

    // Every project in the solution, solution folders expanded, so the tree can be checked without the Solution Explorer.
    private object ListProjects()
    {
        var list = new List<object>();
        foreach (Project project in dte.Solution.Projects)
        {
            AddProject(project, list);
        }

        return new { projects = list };
    }

    private static void AddProject(Project project, List<object> list)
    {
        if (project.Kind == SolutionFolderKind)
        {
            foreach (ProjectItem item in project.ProjectItems)
            {
                if (item.SubProject is { } nested)
                {
                    AddProject(nested, list);
                }
            }

            return;
        }

        try
        {
            list.Add(new { name = project.Name, fullName = project.FullName, kind = project.Kind });
        }
        catch (Exception ex)
        {
            // An unloaded project can refuse to report its file; list it by name rather than failing the whole call.
            list.Add(new { name = project.Name, fullName = (string?)null, kind = project.Kind, error = ex.Message });
        }
    }

    // ---- Phase 3: solution and projects ----

    // The DTE TargetFramework property is a packed version number; the moniker is the readable one.
    internal static string PropertyToRead(string name) => name == "TargetFramework" ? "TargetFrameworkMoniker" : name;

    // The project system answers "" for a name it does not know.
    internal static string? PropertyText(object? value) => NullIfEmpty(value?.ToString());

    // Adding a file twice opens a dialog that blocks the UI thread.
    internal static void RequireNotInProject(bool present, string file, string projectName)
    {
        if (present)
        {
            throw new ArgumentException(Strings.Format("ProjectItemExists", file, projectName));
        }
    }

    // Reads named project properties. An unknown name gives null, not an error.
    private object ProjectProperties(string projectName, IReadOnlyList<string> names)
    {
        var project = FindProject(projectName) ?? throw new ArgumentException(Strings.Format("NoProjectNamed", projectName));
        var values = new Dictionary<string, string?>();
        foreach (var name in names)
        {
            try
            {
                values[name] = PropertyText(project.Properties.Item(PropertyToRead(name)).Value);
            }
            catch (COMException)
            {
                values[name] = null;
            }
        }

        return new { project = projectName, values };
    }

    // mode "fromFile" adds an existing file. mode "fromNew" creates a file from a template path (template is required).
    private object AddProjectItem(string projectName, string file, string mode, string? template, bool confirm)
    {
        var project = FindProject(projectName) ?? throw new ArgumentException(Strings.Format("NoProjectNamed", projectName));
        if (mode == "fromNew" && string.IsNullOrEmpty(template))
        {
            throw new ArgumentException(Strings.Get("TemplateRequiredForNew"));
        }

        if (mode is not ("fromFile" or "fromNew"))
        {
            throw new ArgumentException(Strings.Format("UnknownItemMode", mode));
        }

        if (mode == "fromFile")
        {
            RequireNotInProject(FindProjectItemIn(project.ProjectItems, file) is not null, file, projectName);
        }

        var change = new { project = projectName, file, mode, template };
        if (!confirm)
        {
            return new { planned = true, would = change };
        }

        if (mode == "fromFile")
        {
            project.ProjectItems.AddFromFile(file);
        }
        else
        {
            project.ProjectItems.AddFromTemplate(template!, file);
        }

        return new { planned = false, applied = change };
    }

    // Removes the item from the project. The file stays on disk; the result says so.
    private object RemoveProjectItem(string projectName, string file, bool confirm)
    {
        var project = FindProject(projectName) ?? throw new ArgumentException(Strings.Format("NoProjectNamed", projectName));
        var item = FindProjectItemIn(project.ProjectItems, file) ?? throw new ArgumentException(Strings.Format("NoProjectItemFor", file));
        var change = new { project = projectName, file, stays_on_disk = true };
        if (!confirm)
        {
            return new { planned = true, would = change };
        }

        item.Remove();
        return new { planned = false, applied = change };
    }

    // Closes the solution. Dirty documents are refused unless saveFirst is set, because SuppressUI would discard them silently.
    private object CloseSolution(bool saveFirst, bool confirm)
    {
        var dirty = new List<string>();
        foreach (Document document in dte.Documents)
        {
            if (!document.Saved)
            {
                dirty.Add(document.FullName);
            }
        }

        var change = new { solution = NullIfEmpty(dte.Solution.FullName), save_first = saveFirst, dirty_documents = dirty };
        if (!confirm)
        {
            return new { planned = true, would = change };
        }

        if (!saveFirst && dirty.Count > 0)
        {
            throw new ArgumentException(Strings.Format("SolutionHasDirtyDocuments", string.Join(", ", dirty)));
        }

        dte.Solution.Close(saveFirst);
        return new { planned = false, applied = change };
    }

    // Saves every dirty document, then quits this Visual Studio instance (graceful: VS runs its own shutdown). The quit is
    // deferred so the bridge can send this reply before the process goes away.
    private object QuitInstance(bool confirm)
    {
        var dirty = new List<string>();
        foreach (Document document in dte.Documents)
        {
            if (!document.Saved)
            {
                dirty.Add(document.FullName);
            }
        }

        var change = new { solution = NullIfEmpty(dte.Solution.FullName), save_first = true, dirty_documents = dirty };
        if (!confirm)
        {
            return new { planned = true, would = change };
        }

        if (dirty.Count > 0)
        {
            dte.ExecuteCommand("File.SaveAll");
        }

        _ = Microsoft.VisualStudio.Shell.ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
        {
            await System.Threading.Tasks.Task.Delay(1000);
            await Microsoft.VisualStudio.Shell.ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            dte.Quit();
        });
        return new { planned = false, applied = change };
    }

    private static ProjectItem? FindProjectItemIn(ProjectItems? items, string file)
    {
        if (items is null)
        {
            return null;
        }

        foreach (ProjectItem item in items)
        {
            if (item.FileCount > 0 && item.FileNames[1] is string path && SameFile(path, file))
            {
                return item;
            }

            var nested = item.SubProject is { } sub ? FindProjectItemIn(sub.ProjectItems, file) : FindProjectItemIn(item.ProjectItems, file);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }
}
