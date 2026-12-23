using AiDevHelpers.IdeHelpers.Engines;
using Newtonsoft.Json.Linq;

namespace AiDevHelpers.IdeHelpers.Vs;

/// <summary>One package to move to a version in one project (full project path).</summary>
internal sealed record PackageUpdateItem(string Project, string Package, string Version);

/// <summary>What happened to one item. The property names are the action's reply.</summary>
internal sealed record PackageUpdateResult(string project, string package, string version, bool ok, string? error);

/// <summary>The Visual Studio calls an update needs, so the batch rules can be tested without an IDE.</summary>
internal interface IPackageInstallSeam
{
    /// <summary>The loaded project at this full path, or null.</summary>
    Task<object?> FindProjectAsync(string path);

    Task InstallAsync(object project, string package, string version);

    /// <summary>Writes the project file: an install into a plain PackageReference stays unsaved without this.</summary>
    Task SaveAsync(object project);
}

/// <summary>Applies package updates one by one. A failed item is reported and the rest still run.</summary>
internal sealed class PackageUpdateBatch(IPackageInstallSeam installer, Func<TimeSpan, Task> delay, int attempts)
{
    private static readonly TimeSpan RetryWait = TimeSpan.FromSeconds(2);

    public static IReadOnlyList<PackageUpdateItem> Parse(JToken args)
    {
        var items = (args as JObject)?["items"] as JArray;
        if (items is null || items.Count == 0)
        {
            throw new ArgumentException(Strings.Get("PackageItemsRequired"));
        }

        return items.Select(item => new PackageUpdateItem(Required(item, "project"), Required(item, "package"), Required(item, "version"))).ToList();
    }

    public async Task<IReadOnlyList<PackageUpdateResult>> RunAsync(IReadOnlyList<PackageUpdateItem> items)
    {
        var results = new List<PackageUpdateResult>();
        foreach (var item in items)
        {
            string? error;
            try
            {
                error = await ApplyAsync(item);
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }

            results.Add(new PackageUpdateResult(item.Project, item.Package, item.Version, error is null, error));
        }

        return results;
    }

    private async Task<string?> ApplyAsync(PackageUpdateItem item)
    {
        var project = await installer.FindProjectAsync(item.Project);
        if (project is null)
        {
            return Strings.Format("NoProjectNamed", item.Project);
        }

        // NuGet throws InvalidOperationException while a project is still loading or restoring, so that one error is retried.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await installer.InstallAsync(project, item.Package, item.Version);
                break;
            }
            catch (InvalidOperationException) when (attempt < attempts)
            {
                await delay(RetryWait);
            }
        }

        await installer.SaveAsync(project);
        return null;
    }

    private static string Required(JToken item, string name) =>
        (string?)item[name] is { Length: > 0 } value ? value : throw new ArgumentException(Strings.Get("PackageItemsRequired"));
}
