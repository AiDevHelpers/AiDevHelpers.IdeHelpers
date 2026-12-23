using AiDevHelpers.IdeHelpers.Engines;

namespace AiDevHelpers.IdeHelpers.Vs;

/// <summary>What a .vsix says about itself.</summary>
internal sealed record ExtensionFile(string Identifier, Version Version, bool AllUsers);

/// <summary>The copy Visual Studio already has. <see cref="Handle" /> is Visual Studio's own object for it.</summary>
internal sealed record InstalledVsExtension(Version Version, bool PerMachine, object Handle);

/// <summary>
/// The action's reply. <see cref="pending" />: Visual Studio applies the change only after it closes, so the result is not yet visible.
/// </summary>
internal sealed record ExtensionInstallResult(bool ok, bool pending, bool restartRequired, string? error);

/// <summary>The extension manager calls an install needs, so the rules can be tested without an IDE.</summary>
internal interface IExtensionInstallSeam
{
    ExtensionFile Read(string path);

    InstalledVsExtension? Find(string identifier);

    void Uninstall(InstalledVsExtension installed);

    /// <summary>Installs for the current user. True when Visual Studio must restart to apply it.</summary>
    bool Install(string path);
}

internal static class ExtensionInstallRules
{
    // The bridge's own extension: replacing it from inside would remove the code that is answering.
    private const string OwnPrefix = "AiDevHelpers.";

    public static ExtensionInstallResult Run(IExtensionInstallSeam manager, string? path)
    {
        if (path is null || !path.EndsWith(".vsix", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
        {
            return Refused(Strings.Format("VsixFileRequired", path ?? string.Empty));
        }

        try
        {
            var file = manager.Read(path);
            if (file.Identifier.StartsWith(OwnPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return Refused(Strings.Format("VsixIsBridge", file.Identifier));
            }

            var installed = manager.Find(file.Identifier);
            if (file.AllUsers || installed?.PerMachine == true)
            {
                return Refused(Strings.Format("VsixPerMachine", file.Identifier));
            }

            if (installed is not null)
            {
                if (installed.Version >= file.Version)
                {
                    return Refused(Strings.Format("VsixNotNewer", file.Identifier, installed.Version, file.Version));
                }

                manager.Uninstall(installed);
            }

            var restart = manager.Install(path);
            return new ExtensionInstallResult(true, restart, restart, null);
        }
        catch (Exception ex)
        {
            return Refused(ex.Message);
        }
    }

    private static ExtensionInstallResult Refused(string error) => new(false, false, false, error);
}
