using AiDevHelpers.IdeHelpers.Vs;
using Xunit;

namespace AiDevHelpers.IdeHelpers.Vs.Tests;

public sealed class ExtensionInstallRulesTests : IDisposable
{
    private readonly string _vsix = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".vsix");

    public ExtensionInstallRulesTests() => File.WriteAllText(_vsix, "x");

    public void Dispose() => File.Delete(_vsix);

    private sealed class FakeManager : IExtensionInstallSeam
    {
        public ExtensionFile File { get; set; } = new("pub.tool", new Version(2, 0), AllUsers: false);
        public InstalledVsExtension? Installed { get; set; }
        public Exception? InstallError { get; set; }
        public List<string> Calls { get; } = [];

        public ExtensionFile Read(string path) => File;

        public InstalledVsExtension? Find(string identifier) => Installed;

        public void Uninstall(InstalledVsExtension installed) => Calls.Add("uninstall");

        public bool Install(string path)
        {
            Calls.Add("install");
            return InstallError is null ? true : throw InstallError;
        }
    }

    private static InstalledVsExtension Old(string version, bool perMachine = false) => new(new Version(version), perMachine, new object());

    [Fact]
    public void A_new_extension_is_installed_and_waits_for_Visual_Studio_to_close()
    {
        var manager = new FakeManager();
        var result = ExtensionInstallRules.Run(manager, _vsix);
        Assert.Equal((true, true, true, (string?)null), (result.ok, result.pending, result.restartRequired, result.error));
        Assert.Equal(["install"], manager.Calls);
    }

    [Fact]
    public void An_older_installed_version_is_replaced()
    {
        var manager = new FakeManager { Installed = Old("1.0") };
        Assert.True(ExtensionInstallRules.Run(manager, _vsix).ok);
        Assert.Equal(["uninstall", "install"], manager.Calls);
    }

    [Theory]
    [InlineData("2.0")]
    [InlineData("3.0")]
    public void The_same_or_a_newer_installed_version_is_left_alone(string installed)
    {
        var manager = new FakeManager { Installed = Old(installed) };
        var result = ExtensionInstallRules.Run(manager, _vsix);
        Assert.False(result.ok);
        Assert.Contains(installed, result.error);
        Assert.Empty(manager.Calls);
    }

    [Fact]
    public void A_per_machine_extension_is_refused()
    {
        Assert.False(ExtensionInstallRules.Run(new FakeManager { Installed = Old("1.0", perMachine: true) }, _vsix).ok);
        var allUsers = new FakeManager { File = new("pub.tool", new Version(2, 0), AllUsers: true) };
        Assert.False(ExtensionInstallRules.Run(allUsers, _vsix).ok);
        Assert.Empty(allUsers.Calls);
    }

    [Fact]
    public void The_bridge_extension_is_never_changed_from_inside_itself()
    {
        var manager = new FakeManager { File = new("AiDevHelpers.Installers.Vs2026.Installer.X", new Version(2, 0), AllUsers: false) };
        Assert.False(ExtensionInstallRules.Run(manager, _vsix).ok);
        Assert.Empty(manager.Calls);
    }

    [Fact]
    public void A_missing_or_other_file_is_refused()
    {
        var manager = new FakeManager();
        Assert.False(ExtensionInstallRules.Run(manager, _vsix + ".missing.vsix").ok);
        Assert.False(ExtensionInstallRules.Run(manager, typeof(FakeManager).Assembly.Location).ok);
        Assert.Empty(manager.Calls);
    }

    [Fact]
    public void An_installer_error_is_reported()
    {
        var result = ExtensionInstallRules.Run(new FakeManager { InstallError = new InvalidOperationException("boom") }, _vsix);
        Assert.False(result.ok);
        Assert.Equal("boom", result.error);
    }
}
