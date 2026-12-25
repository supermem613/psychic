using System.Diagnostics;
using System.Globalization;

namespace PSychic.Tests;

public sealed class SystemReadTests
{
    [Fact]
    public void ProcessReadFindsSelfById()
    {
        using var current = Process.GetCurrentProcess();
        var table = SystemReads.Read(Step("process", ("id", current.Id.ToString(CultureInfo.InvariantCulture))), default);

        Assert.NotNull(table);
        Assert.Equal(new[] { "Id", "ProcessName", "CPU", "WS" }, table.Columns);
        var row = Assert.Single(table.Rows);
        Assert.Equal(current.Id, Assert.IsType<int>(row["Id"]));
        Assert.False(string.IsNullOrWhiteSpace(row.Text("ProcessName")));
        Assert.True(Assert.IsType<double>(row["CPU"]) >= 0);
        Assert.True(Assert.IsType<long>(row["WS"]) >= 0);

        Assert.Null(SystemReads.Read(Step("process", ("id", "not-a-number")), default));
    }

    [Fact]
    public void ProcessReadSupportsPrefixAndWildcardBeforeDisplayClipping()
    {
        using var current = Process.GetCurrentProcess();
        var name = current.ProcessName;
        var prefix = name[..Math.Min(3, name.Length)];

        var table = SystemReads.Read(Step("process", ("name", prefix)), default);
        Assert.NotNull(table);
        Assert.Contains(table.Rows, row => row.Text("Name") == name && row.Text("Id") == current.Id.ToString());

        var wildcard = SystemReads.Read(Step("process", ("name", "*")), default);
        Assert.NotNull(wildcard);
        Assert.Contains(wildcard.Rows, row => row.Text("Id") == current.Id.ToString());
        Assert.True(wildcard.Rows.Count > 1, "A pipeline must filter before clipping to the visible rows.");
    }

    [Fact]
    public void DriveAndDateReadsUseRealLocalSnapshots()
    {
        var drive = SystemReads.Read(Step("drive"), default);
        Assert.NotNull(drive);
        Assert.Equal(new[] { "Name", "Used", "Free", "Root" }, drive.Columns);
        Assert.Contains(drive.Rows, row => row.Text("Root") == Path.GetPathRoot(Environment.SystemDirectory));
        Assert.All(drive.Rows, row =>
        {
            Assert.False(string.IsNullOrWhiteSpace(row.Text("Name")));
            Assert.True(Assert.IsType<long>(row["Used"]) >= 0);
            Assert.True(Assert.IsType<long>(row["Free"]) >= 0);
            Assert.False(string.IsNullOrWhiteSpace(row.Text("Root")));
        });

        var date = SystemReads.Read(Step("date", ("format", "yyyy")), default);
        Assert.NotNull(date);
        Assert.Equal(new[] { "Value" }, date.Columns);
        var formatted = Assert.IsType<string>(Assert.Single(date.Rows)["Value"]);
        Assert.Equal(DateTime.Now.Year.ToString(CultureInfo.InvariantCulture), formatted);
        Assert.NotEqual("", SystemReads.Read(Step("date"), default)?.Rows[0].Text("Value"));
    }

    [Fact]
    public void UptimeComputerAndServiceUseLocalSnapshots()
    {
        var uptime = SystemReads.Read(Step("uptime"), default);
        Assert.NotNull(uptime);
        Assert.Equal(new[] { "Uptime" }, uptime.Columns);
        Assert.True(Assert.IsType<TimeSpan>(Assert.Single(uptime.Rows)["Uptime"]) > TimeSpan.Zero);

        var since = SystemReads.Read(Step("uptime", ("since", "")), default);
        Assert.NotNull(since);
        Assert.Equal(new[] { "Since" }, since.Columns);
        Assert.IsType<DateTime>(Assert.Single(since.Rows)["Since"]);

        var computer = SystemReads.Read(Step("computer"), default);
        Assert.NotNull(computer);
        Assert.False(string.IsNullOrWhiteSpace(Assert.Single(computer.Rows).Text("CsName")));
        Assert.False(string.IsNullOrWhiteSpace(computer.Rows[0].Text("OsName")));
        Assert.False(string.IsNullOrWhiteSpace(computer.Rows[0].Text("OsArchitecture")));

        var service = SystemReads.Read(Step("service"), default);
        Assert.NotNull(service);
        Assert.Equal(new[] { "Status", "Name", "DisplayName" }, service.Columns);
        Assert.Contains(service.Rows, row => row.Text("Name").Equals("EventLog", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void CimAndEventReadsKeepUnknownCimAndRemoteCallsInvalid()
    {
        var unknown = SystemReads.Read(Step("cim", ("classname", "Win32_Bogus")), default);
        Assert.Null(unknown);
        Assert.Null(SystemReads.Read(Step("event", ("logname", @"\\server\log")), default));

        var known = SystemReads.Read(Step("cim", ("classname", "Win32_OperatingSystem")), default);
        Assert.NotNull(known);
        Assert.True(OperatingSystem.IsWindows() ? known.Rows.Count is 1 : known.Hint is not null);

        var eventTable = SystemReads.Read(Step("event",
            ("logname", "Application"), ("maxevents", "5"), ("oldest", "")), default);
        Assert.NotNull(eventTable);
        Assert.True(OperatingSystem.IsWindows()
            ? eventTable.Columns.SequenceEqual(new[] { "Id", "Level", "ProviderName", "TimeCreated" })
            : eventTable.Hint is not null);
    }

    private static ReadStep Step(string op, params (string Name, string? Value)[] arguments)
    {
        var values = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in arguments)
            values[name.ToLowerInvariant()] = value is null ? [] : [value];
        return new ReadStep(op.ToLowerInvariant(), values);
    }
}
