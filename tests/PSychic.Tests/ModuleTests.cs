using System.Management.Automation;
using System.Management.Automation.Runspaces;

namespace PSychic.Tests;

public sealed class ModuleTests
{
    [Fact]
    public void ModuleImportsAndUnloadsInCleanSession()
    {
        using var session = PowerShell.Create(InitialSessionState.CreateDefault2());
        var manifest = Path.Combine(AppContext.BaseDirectory, "PSychic.psd1");
        var result = session.AddCommand("Import-Module")
            .AddParameter("Name", manifest)
            .AddParameter("PassThru")
            .Invoke<PSModuleInfo>();
        Assert.False(session.HadErrors, string.Join(Environment.NewLine, session.Streams.Error));
        var module = Assert.Single(result);
        Assert.Equal("PSychic", module.Name);
        Assert.Equal("Read-PSychicLine", Assert.Single(module.ExportedAliases).Value.Definition);
        session.Commands.Clear();
        session.AddCommand("Remove-Module").AddParameter("ModuleInfo", module).Invoke();
        Assert.False(session.HadErrors, string.Join(Environment.NewLine, session.Streams.Error));
        session.Commands.Clear();
        Assert.Empty(session.AddCommand("Get-Module").AddParameter("Name", module.Name).Invoke());
    }
}
