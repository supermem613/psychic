using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.ServiceProcess;

namespace PSychic;

internal static class SystemReads
{
    internal static bool KnownClass(string? name) => name != null && FixedCimFields.ContainsKey(name);

    internal static bool LocalLog(string? name) => !string.IsNullOrWhiteSpace(name) &&
        !name.StartsWith('/') && !name.Contains("..") &&
        name.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or ' ' or '.' or '/');

    internal static ReadTable? Read(ReadStep step, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            return step.Op switch
            {
                "process" => Processes(step, token) is { } processes ? processes with { SourceType = typeof(Process) } : null,
                "service" when OperatingSystem.IsWindows() => Services(step, token) with { SourceType = typeof(ServiceController) },
                "drive" => Drives(step, token),
                "uptime" when step.Has("since") => new(["Since"], [new() { ["Since"] = DateTime.Now - Uptime }]),
                "uptime" => new(["Uptime"], [new() { ["Uptime"] = Uptime }]),
                "date" => Date(step.Get("format")),
                "computer" when OperatingSystem.IsWindows() => Computer(step, token),
                "event" when OperatingSystem.IsWindows() && LocalLog(step.Get("logname")) => Events(step, token),
                "cim" when OperatingSystem.IsWindows() && KnownClass(step.Get("classname")) => Cim(step, token),
                _ => null
            };
        }
        catch (FormatException) { return null; }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or
            Win32Exception or ManagementException or EventLogException or COMException or IOException)
        {
            return ReadTable.Message("Local snapshot unavailable");
        }
    }

    private static TimeSpan Uptime => TimeSpan.FromMilliseconds(Environment.TickCount64);

    private static ReadTable Date(string? format)
    {
        var now = DateTime.Now;
        if (format != null) return ReadTable.Value(now.ToString(format, CultureInfo.CurrentCulture));
        return new(["Value"], [new()
        {
            ["Value"] = now, ["Year"] = now.Year, ["Month"] = now.Month, ["Day"] = now.Day,
            ["Hour"] = now.Hour, ["Minute"] = now.Minute, ["Second"] = now.Second, ["DayOfWeek"] = now.DayOfWeek
        }]) { SourceType = typeof(DateTime) };
    }

    private static ReadTable? Processes(ReadStep step, CancellationToken token)
    {
        string[] columns = ["Id", "ProcessName", "CPU", "WS"];
        if (step.Get("id") is { } text)
        {
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int id)) return null;
            try
            {
                using var process = Process.GetProcessById(id);
                return new(columns, [ProcessRow(process)]);
            }
            catch (ArgumentException) { return ReadTable.Message("Process not found"); }
        }

        var processes = Process.GetProcesses();
        try
        {
            return ReadTable.From(columns, processes.Where(p =>
            {
                token.ThrowIfCancellationRequested();
                return ReadStep.Matches(p.ProcessName, step.Get("name"));
            }).Select(ProcessRow));
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    private static ReadRow ProcessRow(Process process)
    {
        var row = new ReadRow
        {
            ["Id"] = process.Id, ["Name"] = process.ProcessName, ["ProcessName"] = process.ProcessName,
            ["WS"] = process.WorkingSet64, ["WorkingSet64"] = process.WorkingSet64,
            ["Handles"] = process.HandleCount, ["PM"] = process.PagedMemorySize64,
            ["NPM"] = process.NonpagedSystemMemorySize64, ["SI"] = process.SessionId
        };
        try { row["CPU"] = process.TotalProcessorTime.TotalSeconds; }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or Win32Exception)
        {
            // A protected or exiting process has unknown CPU time, not zero.
            row["CPU"] = null;
        }
        return row;
    }

    [SupportedOSPlatform("windows")]
    private static ReadTable Services(ReadStep step, CancellationToken token)
    {
        var services = ServiceController.GetServices();
        try
        {
            return ReadTable.From(["Status", "Name", "DisplayName"], services.Where(s =>
            {
                token.ThrowIfCancellationRequested();
                return ReadStep.Matches(s.ServiceName, step.Get("name")) &&
                    ReadStep.Matches(s.DisplayName, step.Get("displayname"));
            }).Select(s => new ReadRow
            {
                ["Status"] = s.Status.ToString(), ["Name"] = s.ServiceName,
                ["ServiceName"] = s.ServiceName, ["DisplayName"] = s.DisplayName
            }));
        }
        finally
        {
            foreach (var service in services) service.Dispose();
        }
    }

    private static ReadTable Drives(ReadStep step, CancellationToken token)
    {
        var output = new List<ReadRow>();
        if (ReadStep.Matches("FileSystem", step.Get("psprovider")))
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                token.ThrowIfCancellationRequested();
                string name = drive.Name[..1];
                if (!ReadStep.Matches(name, step.Get("name")) || LocalVolume.Device(name + ":") == null) continue;
                long free = drive.AvailableFreeSpace;
                output.Add(new()
                {
                    ["Name"] = name, ["Used"] = drive.TotalSize - free, ["Free"] = free,
                    ["Root"] = drive.Name, ["Provider"] = "FileSystem"
                });
            }
        }
        return new(["Name", "Used", "Free", "Root"], output);
    }

    [SupportedOSPlatform("windows")]
    private static ReadTable? Computer(ReadStep step, CancellationToken token)
    {
        var os = Instances("Win32_OperatingSystem", token).FirstOrDefault();
        var cs = Instances("Win32_ComputerSystem", token).FirstOrDefault();
        if (os == null || cs == null) return ReadTable.Message("Computer information unavailable");
        var row = new ReadRow
        {
            ["CsName"] = cs["Name"], ["CsModel"] = cs["Model"], ["CsManufacturer"] = cs["Manufacturer"],
            ["CsSystemType"] = cs["SystemType"], ["CsTotalPhysicalMemory"] = cs["TotalPhysicalMemory"],
            ["CsNumberOfLogicalProcessors"] = cs["NumberOfLogicalProcessors"],
            ["CsNumberOfProcessors"] = cs["NumberOfProcessors"], ["OsName"] = os["Caption"],
            ["OsArchitecture"] = os["OSArchitecture"], ["OsVersion"] = os["Version"],
            ["OsBuildNumber"] = os["BuildNumber"], ["OsFreePhysicalMemory"] = os["FreePhysicalMemory"],
            ["OsLastBootUpTime"] = os["LastBootUpTime"], ["OsUptime"] = Uptime
        };
        return Project(step, ["CsName", "OsName", "OsArchitecture", "OsUptime", "CsModel"], row.Keys, [row]);
    }

    [SupportedOSPlatform("windows")]
    private static ReadTable? Events(ReadStep step, CancellationToken token)
    {
        int max = int.MaxValue;
        if (step.Get("maxevents") is { } text && (!int.TryParse(text, out max) || max < 1)) return null;
        var query = new EventLogQuery(step.Get("logname")!, PathType.LogName) { ReverseDirection = !step.Has("oldest") };
        using var reader = new EventLogReader(query);
        IEnumerable<ReadRow> Records()
        {
            for (int i = 0; i < max; i++)
            {
                token.ThrowIfCancellationRequested();
                using var record = reader.ReadEvent();
                if (record == null) yield break;
                yield return new()
                {
                    ["Id"] = record.Id, ["Level"] = record.Level, ["ProviderName"] = record.ProviderName,
                    ["TimeCreated"] = record.TimeCreated
                };
            }
        }
        return ReadTable.From(["Id", "Level", "ProviderName", "TimeCreated"], Records());
    }

    [SupportedOSPlatform("windows")]
    private static ReadTable? Cim(ReadStep step, CancellationToken token)
    {
        string name = step.Get("classname")!;
        return Project(step, FixedCimDefaults[name], FixedCimFields[name], Instances(name, token));
    }

    [SupportedOSPlatform("windows")]
    private static IEnumerable<ReadRow> Instances(string name, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // The query is built exclusively from this fixed local schema, never input text.
        string canonical = FixedCimFields.Keys.Single(k => k.Equals(name, StringComparison.OrdinalIgnoreCase));
        var fields = FixedCimFields[canonical];
        string filter = canonical == "Win32_LogicalDisk" ? " WHERE DriveType = 3" : "";
        using var search = new ManagementObjectSearcher(@"root\cimv2",
            $"SELECT {string.Join(',', fields)} FROM {canonical}{filter}");
        using var results = search.Get();
        foreach (ManagementObject item in results)
        {
            using (item)
            {
                token.ThrowIfCancellationRequested();
                var row = new ReadRow();
                foreach (string field in fields) row[field] = item.GetPropertyValue(field);
                yield return row;
            }
        }
    }

    private static ReadTable? Project(ReadStep step, string[] defaults, IEnumerable<string> fields, IEnumerable<ReadRow> rows)
    {
        var requested = step.Values("property");
        if (requested.Length == 0) return ReadTable.From(defaults, rows);
        var selected = new List<string>();
        foreach (var pattern in requested)
        {
            var matches = fields.Where(field => System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(pattern, field)).ToArray();
            if (matches.Length == 0) return null;
            selected.AddRange(matches);
        }
        var columns = selected.Distinct().ToArray();
        return ReadTable.From(columns, rows.Select(source =>
        {
            var row = new ReadRow();
            foreach (var column in columns) row[column] = source[column];
            return row;
        }));
    }

    private static readonly Dictionary<string, string[]> FixedCimFields = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Win32_Process"] = ["ProcessId", "Name", "ExecutablePath", "WorkingSetSize", "UserModeTime", "KernelModeTime", "Caption"],
        ["Win32_Service"] = ["Name", "DisplayName", "State", "Status", "StartMode"],
        ["Win32_OperatingSystem"] = ["Caption", "Version", "BuildNumber", "OSArchitecture", "TotalVisibleMemorySize", "FreePhysicalMemory", "LastBootUpTime"],
        ["Win32_ComputerSystem"] = ["Name", "Manufacturer", "Model", "SystemType", "NumberOfProcessors", "NumberOfLogicalProcessors", "TotalPhysicalMemory"],
        ["Win32_LogicalDisk"] = ["DeviceID", "DriveType", "Size", "FreeSpace", "VolumeName", "FileSystem"],
        ["Win32_Processor"] = ["DeviceID", "Name", "Manufacturer", "NumberOfCores", "NumberOfLogicalProcessors", "MaxClockSpeed", "Architecture"]
    };

    private static readonly Dictionary<string, string[]> FixedCimDefaults = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Win32_Process"] = ["ProcessId", "Name", "ExecutablePath", "WorkingSetSize"],
        ["Win32_Service"] = ["Name", "DisplayName", "State", "Status"],
        ["Win32_OperatingSystem"] = ["Caption", "Version", "OSArchitecture", "TotalVisibleMemorySize", "FreePhysicalMemory"],
        ["Win32_ComputerSystem"] = ["Name", "Manufacturer", "Model", "TotalPhysicalMemory"],
        ["Win32_LogicalDisk"] = ["DeviceID", "DriveType", "Size", "FreeSpace", "FileSystem"],
        ["Win32_Processor"] = ["DeviceID", "Name", "NumberOfCores", "NumberOfLogicalProcessors", "MaxClockSpeed"]
    };
}
