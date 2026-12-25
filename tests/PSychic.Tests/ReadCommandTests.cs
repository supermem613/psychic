using System.Management.Automation;
using System.Management.Automation.Runspaces;

namespace PSychic.Tests;

public sealed class ReadCommandTests
{
    [Theory]
    [InlineData("ps chr", "process")]
    [InlineData("Get-Process -Id 4", "process")]
    [InlineData("gps -pid 4", "process")]
    [InlineData("ps -ProcessName pwsh", "process")]
    [InlineData("gps -Name 'pwsh*'", "process")]
    [InlineData("ps | sort CPU -Descending | select Name,Id -First 5", "process")]
    [InlineData("ps | where Name -like 'chrome*'", "process")]
    [InlineData("gci | select Name,Length", "list")]
    [InlineData("gci | measure Length -Sum", "list")]
    [InlineData("gci | group Extension", "list")]
    [InlineData("gc file.txt | sls error", "text")]
    [InlineData("gsv", "service")]
    [InlineData("gsv -ServiceName EventLog", "service")]
    [InlineData("gin -prop OsName", "computer")]
    [InlineData("gcim -Class Win32_OperatingSystem -SelectProperties Caption", "cim")]
    [InlineData("gpv .\\LICENSE -PSProperty Length", "propertyvalue")]
    [InlineData("Test-Path . -Type Container", "test")]
    [InlineData("ps | ? Name -ilike pwsh* | sort CPU -dEsc | select -Fir 2", "process")]
    [InlineData("Get-CimInstance Win32_OperatingSystem", "cim")]
    [InlineData("Get-WinEvent -LogName System -MaxEvents 3", "event")]
    [InlineData("Get-Command Get-Process", "command")]
    [InlineData("Get-Variable", "variable")]
    [InlineData("Test-Path .", "test")]
    [InlineData("Get-FileHash .\\LICENSE", "hash")]
    public void BindsOnlyDedicatedReadProviders(string input, string operation) =>
        Assert.Equal(operation, Plan.Parse(input, input.Length)?.Op);

    [Theory]
    [InlineData("ps | where { $_.Name -like '*' }")]
    [InlineData("ps | select @{Name='x';Expression={exit}}")]
    [InlineData("ps | stop-process")]
    [InlineData("ps -ComputerName other")]
    [InlineData("ps -id $PID")]
    [InlineData("ps -Id 1 -Id 2")]
    [InlineData("gci | select Name > output")]
    [InlineData("ps | sort $(Get-Date)")]
    [InlineData("ps | where name -like \"$env:USERNAME*\"")]
    [InlineData("ps | sort -Descending:$false")]
    [InlineData("ps | % Name")]
    [InlineData("Get-Variable -ValueOnly")]
    [InlineData("Get-Module -ListAvailable")]
    [InlineData("Get-Help Get-Command -Online")]
    [InlineData("Get-CimInstance -Query 'select * from Win32_Product'")]
    [InlineData("Get-WinEvent -Path remote.evtx")]
    [InlineData(@"Get-WinEvent -LogName \\server\log")]
    [InlineData("Get-CimInstance Win32_Product")]
    [InlineData("gc file.txt -Raw | measure")]
    [InlineData("ps | sort")]
    [InlineData("ps -i 3")]
    [InlineData("ps | sort CPU -d")]
    [InlineData("ps | where Name -like '[p]wsh'")]
    [InlineData("ps | where Name -notlike 'x[0-9]'")]
    [InlineData("sls -Pattern hit -LiteralPath '*.txt'")]
    [InlineData("sls -Pattern hit -Path '[ab].txt'")]
    [InlineData("gpv .")]
    [InlineData("h -Id 0")]
    [InlineData("ps | select -First 2 -Last 3")]
    [InlineData("Get-Process -Name pwsh; New-Item nope")]
    [InlineData("rm x | select Name")]
    [InlineData("Get-Content foo | & 'select' Name")]
    public void RejectsDynamicOrUnsupportedQueries(string input) => Assert.Null(Plan.Parse(input, input.Length));

    [Fact]
    public void SessionReadsUseLoadedMetadataWithoutInvokingFunctionsOrLeakingValues()
    {
        using var shell = PowerShell.Create(InitialSessionState.CreateDefault2());
        shell.AddScript("""
            param($manifest)
            $ErrorActionPreference = 'Stop'
            Import-Module $manifest
            $global:PreviewSentinel = 'private-value'
            function global:PreviewExample { $global:PreviewSentinel = 'executed' }
            Set-Alias -Scope Global -Name pvexample -Value PreviewExample
            $view = [PSychic.PreviewSession]::new()
            try {
                foreach ($line in 'gal pvexample','gcm PreviewExample','gv PreviewSentinel','gmo PSychic','help Get-Process','Get-ExecutionPolicy','gjb') {
                    $view.Update($line, $line.Length, $PWD.ProviderPath, 1).GetAwaiter().GetResult() | Out-Null
                    "$line=$($view.Result)"
                }
                $global:PreviewSentinel
            } finally { $view.Dispose() }
            """).AddArgument(Path.Join(AppContext.BaseDirectory, "PSychic.psd1"));
        var output = shell.Invoke<string>();
        Assert.False(shell.HadErrors, string.Join(Environment.NewLine, shell.Streams.Error));
        Assert.Contains("PreviewExample", output[0]);
        Assert.Contains("Function", output[1]);
        Assert.Contains("String", output[2]);
        Assert.DoesNotContain("private-value", output[2]);
        Assert.Contains("0.1.0", output[3]);
        Assert.Contains("process", output[4], StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(output[5].Split('=')[1]);
        Assert.Equal("gjb=No matches", output[6]);
        Assert.Equal("private-value", output[7]);
    }

    [Fact]
    public async Task FileCommandsAndPipelinesUseTheRealPromptEntryPoint()
    {
        var root = Directory.CreateTempSubdirectory("PSychic-reads-");
        try
        {
            File.WriteAllText(Path.Join(root.FullName, "one.txt"), "ok\nERROR here\n");
            File.WriteAllText(Path.Join(root.FullName, "two.txt"), "more\n");
            using var session = new PreviewSession();
            async Task<string?> Preview(string line)
            {
                await session.Update(line, line.Length, root.FullName, 4);
                return session.Result;
            }
            Assert.Equal("14", await Preview("gpv one.txt Length"));
            Assert.Equal("True", await Preview("Test-Path one.txt -Type Leaf"));
            Assert.Equal("False", await Preview("Test-Path absent.txt"));
            Assert.Equal(root.FullName, await Preview("pwd"));
            Assert.Equal("one", await Preview("Split-Path one.txt -LeafBase"));
            Assert.Equal("folder", await Preview(@"Split-Path folder\one.txt"));
            Assert.Equal(@"\folder\one.txt", await Preview(@"Split-Path C:\folder\one.txt -NoQualifier"));
            Assert.Null(await Preview("Resolve-Path absent.txt"));
            Assert.Null(await Preview(@"Test-Path \\server\share\absent"));
            Assert.Null(await Preview("Test-Path env:PATH"));
            Assert.Null(await Preview("sls '(?=ok)' one.txt"));
            Assert.Equal(Path.Join(root.FullName, "one.txt"), await Preview("rvpa one.txt"));
            Assert.Contains("ERROR here", await Preview("sls error one.txt"));
            Assert.Contains("ERROR here", await Preview("gc one.txt | sls error"));
            Assert.Null(await Preview("gc one.txt | where Line -like '[o]k'"));
            Assert.Null(await Preview("sls -Pattern error -LP '*.txt'"));
            Assert.Equal("True", await Preview("Test-Path *.txt -Type Leaf"));
            Assert.Equal("False", await Preview("Test-Path *.txt -Type Container"));
            Assert.Equal("2", await Preview("gi *.txt | measure"));
            Assert.Equal("2", await Preview("rvpa *.txt | measure"));
            Assert.Equal("2", await Preview("gp *.txt -Name Length | measure"));
            Assert.Equal("one.txt", await Preview("gci | sort Length -desc | select Name -First 1"));
            Assert.Contains("Sum: 19", await Preview("gci | measure Length -Sum"));
            Assert.Contains("Count: 2", await Preview("gci | group Extension"));
            Assert.Equal("2", await Preview("gc one.txt | measure"));
            Assert.Equal("0", await Preview("gc one.txt | where Length -gt 1KB | measure"));
            Assert.Equal("1", await Preview("gci | where Length -gt 0xA | measure"));
            Assert.Null(await Preview("gci | where Length -gt invalid"));
            Assert.Null(await Preview(@"Get-FileHash \\server\share\file.txt"));
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public void CurrentTabHistoryAndVariablesNeverRunUserGetters()
    {
        using var shell = PowerShell.Create(InitialSessionState.CreateDefault2());
        shell.AddScript("'history-fixture'").Invoke(null, new PSInvocationSettings { AddToHistory = true });
        shell.Commands.Clear();
        var variable = new ProbeVariable();
        shell.Runspace.SessionStateProxy.PSVariable.Set(variable);
        shell.AddScript("""
            param($manifest)
            $ErrorActionPreference = 'Stop'
            Import-Module $manifest
            $view = [PSychic.PreviewSession]::new()
            try {
                $before = @(Get-Module | ForEach-Object Name)
                foreach ($line in 'gv GetterProbe','h -Count 1','gcm Get-Command','Get-ExecutionPolicy -List','gcm Get-CimInstance') {
                    $null = $view.Update($line, $line.Length, $PWD.ProviderPath, 2).GetAwaiter().GetResult()
                    $view.Result
                }
                ($before -join ',') -eq (@(Get-Module | ForEach-Object Name) -join ',')
            } finally { $view.Dispose() }
            """).AddArgument(Path.Join(AppContext.BaseDirectory, "PSychic.psd1"));
        var output = shell.Invoke<string>();
        Assert.False(shell.HadErrors, string.Join(Environment.NewLine, shell.Streams.Error));
        Assert.Contains("GetterProbe", output[0]);
        Assert.Equal(0, variable.Reads);
        Assert.Contains("history-fixture", output[1]);
        Assert.Contains("Cmdlet", output[2]);
        Assert.Contains("MachinePolicy", output[3]);
        Assert.Contains("not loaded", output[4], StringComparison.OrdinalIgnoreCase);
        Assert.Equal("True", output[5]);
    }

    private sealed class ProbeVariable() : PSVariable("GetterProbe")
    {
        public int Reads { get; private set; }
        public override object? Value
        {
            get { Reads++; throw new InvalidOperationException("Getter invoked"); }
            set => base.Value = value;
        }
    }

    [Fact]
    public async Task ProcessPreviewAndPipelinesUseTheSameLiveSnapshotFields()
    {
        using var session = new PreviewSession();
        async Task<string?> Preview(string input)
        {
            await session.Update(input, input.Length, AppContext.BaseDirectory);
            return session.Result;
        }
        string pid = Environment.ProcessId.ToString();
        Assert.Contains(pid, await Preview("Get-Process -Id " + pid));
        Assert.Equal(pid, await Preview("ps | where Id -eq " + pid + " | select Id"));
        Assert.NotNull(await Preview("gps | sort CPU -Descending | select -First 5"));
        Assert.Contains("Property", await Preview("ps | gm Name"));
        Assert.Contains("Method", await Preview("ps | gm Refresh"));
        Assert.Contains("Get-Process", await Preview("help gps"));
        Assert.Contains("processes", await Preview("help gps"));
        Assert.Contains("Get-Content", await Preview("help gc"));
        Assert.Null(await Preview("gcim Win32_OperatingSystem -Property Caption,DoesNotExist"));
        Assert.Null(await Preview("gin -Property OsName,DoesNotExist"));
        Assert.Equal(DateTime.Now.Year.ToString(), await Preview("Get-Date | select Year"));
        Assert.Null(await Preview("ps | where { throw 'no' }"));
    }
}
