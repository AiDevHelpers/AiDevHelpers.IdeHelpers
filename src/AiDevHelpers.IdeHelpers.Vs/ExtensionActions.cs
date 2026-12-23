using System.IO.Compression;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Xml.Linq;
using AiDevHelpers.IdeHelpers.Engines;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Threading;
using Newtonsoft.Json.Linq;
using Task = System.Threading.Tasks.Task;

namespace AiDevHelpers.IdeHelpers.Vs;

/// <summary>
/// Installs or updates a .vsix through this instance's extension manager. The manager's assemblies ship only with Visual Studio
/// (no package), so they are called by reflection and the build needs no path into an install.
/// </summary>
internal sealed class ExtensionActions : IExtensionInstallSeam
{
    private const string Assembly = "Microsoft.VisualStudio.ExtensionManager";

    private object? _manager;
    private Type? _contract;

    public async Task<object> InstallAsync(JToken args)
    {
        var path = (string?)args["vsixPath"];
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        _contract = Type.GetType($"{Assembly}.IVsExtensionManager, {Assembly}", true)!;
        _manager = ServiceProvider.GlobalProvider.GetService(Type.GetType($"{Assembly}.SVsExtensionManager, {Assembly}", true)!)
            ?? throw new NotSupportedException(Strings.Get("ExtensionManagerMissing"));
        await TaskScheduler.Default;
        return ExtensionInstallRules.Run(this, path);
    }

    public ExtensionFile Read(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var entry = zip.GetEntry("extension.vsixmanifest") ?? throw new InvalidDataException(Strings.Format("VsixFileRequired", path));
        using var stream = entry.Open();
        var root = XDocument.Load(stream).Root!;
        var ns = root.Name.Namespace;
        var identity = root.Element(ns + "Metadata")?.Element(ns + "Identity")
            ?? throw new InvalidDataException(Strings.Format("VsixFileRequired", path));
        var allUsers = (string?)root.Element(ns + "Installation")?.Attribute("AllUsers");
        return new ExtensionFile(
            (string)identity.Attribute("Id")!,
            Version.Parse((string)identity.Attribute("Version")!),
            string.Equals(allUsers, "true", StringComparison.OrdinalIgnoreCase));
    }

    public InstalledVsExtension? Find(string identifier)
    {
        var arguments = new object?[] { identifier, null };
        if (!(bool)Call("TryGetInstalledExtension", arguments)!)
        {
            return null;
        }

        var installed = arguments[1]!;
        var header = Property(installed, "Header")!;
        var perMachine = Property(header, "AllUsers") is true || Property(installed, "InstalledPerMachine") is true;
        return new InstalledVsExtension((Version)Property(header, "Version")!, perMachine, installed);
    }

    public void Uninstall(InstalledVsExtension installed) => Call("Uninstall", [installed.Handle]);

    public bool Install(string path)
    {
        var extension = Call("CreateInstallableExtension", [path]);
        var restartReason = Call("Install", [extension, false]);
        return Convert.ToInt32(restartReason) != 0;
    }

    // The members sit on IVsExtensionManager or one of the interfaces it extends; match by name and argument count.
    private object? Call(string name, object?[] arguments)
    {
        var method = new[] { _contract! }.Concat(_contract!.GetInterfaces())
            .SelectMany(type => type.GetMethods())
            .First(m => m.Name == name && m.GetParameters().Length == arguments.Length
                && m.GetParameters().Zip(arguments, Fits).All(fits => fits));
        try
        {
            return method.Invoke(_manager, arguments);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    private static bool Fits(ParameterInfo parameter, object? argument) =>
        parameter.ParameterType.IsByRef || (argument is not null && parameter.ParameterType.IsInstanceOfType(argument));

    private static object? Property(object target, string name) =>
        new[] { target.GetType() }.Concat(target.GetType().GetInterfaces())
            .Select(type => type.GetProperty(name))
            .FirstOrDefault(property => property is not null)?.GetValue(target);
}
