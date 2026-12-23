using EnvDTE;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Threading;
using Newtonsoft.Json.Linq;
using NuGet.VisualStudio;
using Task = System.Threading.Tasks.Task;

namespace AiDevHelpers.IdeHelpers.Vs;

/// <summary>
/// NuGet updates through Visual Studio. Unlike the other actions these do not run on the UI thread: an install can take long and
/// NuGet needs the UI thread itself, so only the DTE calls switch to it.
/// </summary>
internal sealed class PackageActions(DTE dte) : IPackageInstallSeam
{
    // Retries of one item while its project loads, two seconds apart. They stay inside the bridge's 60 second action limit.
    private const int Attempts = 15;
    private const string SolutionFolderKind = "{66A26720-8FB5-11D2-AA7E-00C04F688DDE}";

    public async Task<object> UpdateAsync(JToken args)
    {
        var items = PackageUpdateBatch.Parse(args);
        await TaskScheduler.Default;
        var results = await new PackageUpdateBatch(this, Task.Delay, Attempts).RunAsync(items);
        return new { results };
    }

    public async Task<object?> FindProjectAsync(string path)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        var full = Path.GetFullPath(path);
        var found = Projects().FirstOrDefault(project =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return PathCompare(project.FullName, full);
        });
        await TaskScheduler.Default;
        return found;
    }

    public async Task InstallAsync(object project, string package, string version)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        var model = ServiceProvider.GlobalProvider.GetService(typeof(SComponentModel)) as IComponentModel;
        var installer = model?.GetService<IVsPackageInstaller>() ?? throw new NotSupportedException(nameof(IVsPackageInstaller));
        await TaskScheduler.Default;

        // A null source means the sources configured for the solution.
#pragma warning disable VSTHRD010 // NuGet asks for this call off the UI thread and marshals the project itself.
        installer.InstallPackage(null, (Project)project, package, version, false);
#pragma warning restore VSTHRD010
    }

    public async Task SaveAsync(object project)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        var loaded = (Project)project;
        if (!loaded.Saved)
        {
            loaded.Save();
        }

        await TaskScheduler.Default;
    }

    private static bool PathCompare(string? left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    // dte.Solution.Projects lists solution folders, not the projects inside them.
    private List<Project> Projects()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var found = new List<Project>();
        var pending = new Queue<Project>(dte.Solution.Projects.Cast<Project>());
        while (pending.Count > 0)
        {
            var project = pending.Dequeue();
            if (!string.Equals(project.Kind, SolutionFolderKind, StringComparison.OrdinalIgnoreCase))
            {
                found.Add(project);
                continue;
            }

            foreach (ProjectItem item in project.ProjectItems)
            {
                if (item.SubProject is { } child)
                {
                    pending.Enqueue(child);
                }
            }
        }

        return found;
    }
}
