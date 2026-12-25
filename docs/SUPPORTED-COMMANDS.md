# Supported commands

[Quick Start](../README.md#quick-start) | [File previews](FILE-PREVIEWS.md) | [Pipelines](PIPELINE-EXAMPLES.md)

Type `help gps` or `gcm Get-Process -Syntax` and pause. Both previews use PSychic's
built-in reference. Pressing Enter asks PowerShell instead, so the result can differ.

## How to read the tables

- Each row describes the **preview**, not the full PowerShell cmdlet. Use one command
  or one [supported pipeline](PIPELINE-EXAMPLES.md). Supply literal values such as
  `4`, `'Windows Update'`, or `.\LICENSE`. Omit the prompt prefix.
- Command and parameter names ignore case. PSychic uses a fixed list of PowerShell
  7.7.1 spellings on Windows. It does not resolve custom functions or aliases to
  choose a preview. If you redefined `ls`, the preview still models `Get-ChildItem`.
- An unambiguous parameter prefix works. For example, `gci -rec` means `-Recurse`.
  Even parameters without previews can make a prefix ambiguous. Use `-Force` instead
  of `gci -Fo` and `-Descending` instead of `sort CPU -d`.
- For name filters such as `ps pw`, a plain name matches a **prefix**. Use `*` and `?`
  for simple patterns. A prefix can match more results here than when you press Enter.

## Files and directories

For commands with a path, use a positional path or `-Path`. Where supported,
`-LiteralPath` also accepts `-LP` and `-PSPath`. Do not combine it with `-Path`.
See [file paths and wildcard rules](FILE-PREVIEWS.md#paths-and-wildcards).

| Command | Other spellings | Preview and options |
| --- | --- | --- |
| `Get-ChildItem` | `gci`, `ls`, `dir` | Local names. Defaults to `.`. Supports `-Recurse`, `-Depth`, `-Filter`, `-Name`, `-Force`, and [attribute filters](FILE-PREVIEWS.md#directory-listings). |
| `Get-Content` | `gc`, `cat`, `type` | Numbered text. Supports `-TotalCount`, `-Tail`, `-Raw`, and `-Force`. |
| `ConvertFrom-Json` | | Only directly after `Get-Content`. Shows keys or the selected member. |
| `Import-Csv` | `ipcsv` | Comma-separated headings and the first record. No custom delimiter or header. |
| `Get-Item` | `gi` | File or directory metadata. |
| `Get-ItemProperty` | `gp` | Metadata, optionally restricted to one or more names with `-Name`. |
| `Get-ItemPropertyValue` | `gpv` | One property. Specify both path and name, as in `gpv .\LICENSE Length`. |
| `Test-Path` | | Existence. Use `-PathType` or `-Type` with `Any`, `Leaf`, or `Container`. |
| `Resolve-Path` | `rvpa` | Existing path. Add `-Relative` for a path relative to this directory. |
| `Get-Location` | `gl`, `pwd` | Current filesystem directory. |
| `Join-Path` | | Combine `-Path` and one `-ChildPath`. Does not check existence. |
| `Split-Path` | | Parent by default. Choose one of `-Parent`, `-Leaf`, `-LeafBase`, `-Extension`, `-Qualifier`, or `-NoQualifier`. |
| `Get-FileHash` | | One complete local file. `-Algorithm` accepts `SHA256` (default), `SHA384`, `SHA512`, `SHA1`, or `MD5`. |
| `Get-Acl` | | Owner and permissions for the given path or `.`. Shows security identifiers without account name lookup. |
| `Select-String` | `sls` | Use `-Pattern` and a path, or [search pipeline input](PIPELINE-EXAMPLES.md#search-text). Supports `-SimpleMatch` and `-CaseSensitive`. |

File metadata fields: `Name`, `FullName`, `Length` (bytes), `Extension`, `LastWriteTime`,
`Attributes`, `PSIsContainer`, `Exists`, and `IsReadOnly`. Directory length is blank.
For example, type `gp .\LICENSE -Name Length,LastWriteTime`.

[Change estimates](FILE-PREVIEWS.md#change-estimates) cover `Remove-Item`, `Move-Item`,
`New-Item`, `mkdir`, and `Set-Content`. They are not pipeline sources.

## Local computer

| Command | Other spellings | Preview and options |
| --- | --- | --- |
| `Get-Process` | `gps`, `ps` | All processes, a name (`-Name` or `-ProcessName`), or one numeric `-Id` (`-PID`). |
| `Get-Service` | `gsv` | Local services by `-Name` (`-ServiceName`) or `-DisplayName`. Fields: `Status`, `Name`, `ServiceName`, `DisplayName`. |
| `Get-PSDrive` | `gdr` | Fixed local disks. Filter by `-Name` or `-PSProvider FileSystem`. Fields: `Name`, `Used`, `Free`, `Root`, `Provider`. Sizes are bytes. |
| `Get-Uptime` | | Time since boot. `-Since` shows the estimated boot time. |
| `Get-Date` | | Local date and time. `-Format 'yyyy-MM-dd'` returns formatted text. |
| `Get-ComputerInfo` | `gin` | Selected OS and hardware fields. Use `-Property` to choose columns, for example `gin -Property OsName,OsVersion`. |
| `Get-WinEvent` | | Specify one local `-LogName`. Use `-MaxEvents` and optionally `-Oldest`. Shows `Id`, `Level`, `ProviderName`, and `TimeCreated`, without message bodies. |
| `Get-CimInstance` | `gcim` | One local `-ClassName` from the table below. Use `-Property` (`-SelectProperties`) for selected columns. |

`Get-Process` shows `Id`, `ProcessName`, `CPU` (accumulated seconds, not percent),
and `WS` (working set in bytes). Pipelines can also use `Name`, `WorkingSet64`,
`Handles`, `PM`, `NPM`, and `SI`. A blank CPU value means the time was unavailable.

`Get-ComputerInfo` recognizes `CsName`, `CsModel`, `CsManufacturer`, `CsSystemType`,
`CsTotalPhysicalMemory`, `CsNumberOfLogicalProcessors`, `CsNumberOfProcessors`,
`OsName`, `OsArchitecture`, `OsVersion`, `OsBuildNumber`, `OsFreePhysicalMemory`,
`OsLastBootUpTime`, and `OsUptime`.

### Local CIM classes

Type `gcim Win32_OperatingSystem -Property Caption,Version`. The provider reads fixed
fields under `root\cimv2`. It does not accept a query, filter expression, remote computer,
or custom namespace. For CIM and computer information, every requested property pattern
must match at least one known field.

| Class | Available fields |
| --- | --- |
| `Win32_Process` | `ProcessId`, `Name`, `ExecutablePath`, `WorkingSetSize`, `UserModeTime`, `KernelModeTime`, `Caption` |
| `Win32_Service` | `Name`, `DisplayName`, `State`, `Status`, `StartMode` |
| `Win32_OperatingSystem` | `Caption`, `Version`, `BuildNumber`, `OSArchitecture`, `TotalVisibleMemorySize`, `FreePhysicalMemory`, `LastBootUpTime` |
| `Win32_ComputerSystem` | `Name`, `Manufacturer`, `Model`, `SystemType`, `NumberOfProcessors`, `NumberOfLogicalProcessors`, `TotalPhysicalMemory` |
| `Win32_LogicalDisk` | `DeviceID`, `DriveType`, `Size`, `FreeSpace`, `VolumeName`, `FileSystem`. Fixed disks only (`DriveType = 3`). |
| `Win32_Processor` | `DeviceID`, `Name`, `Manufacturer`, `NumberOfCores`, `NumberOfLogicalProcessors`, `MaxClockSpeed`, `Architecture` |

## Current PowerShell tab

| Command | Other spellings | Preview and options |
| --- | --- | --- |
| `Get-Command` | `gcm` | Loaded aliases, functions, and cmdlets by `-Name`. `-Syntax` switches to the built-in preview reference. |
| `Get-Alias` | `gal` | Alias and definition. Filter by `-Name` or `-Definition`. |
| `Get-Help` | `help` | PSychic synopsis, syntax, and aliases by `-Name`. No online or installed help lookup. |
| `Get-Module` | `gmo` | Loaded module names and versions, optionally by `-Name`. No `-ListAvailable`. |
| `Get-History` | `h`, `ghy`, `history` | Session command lines by `-Id` or `-Count`. This can expose arguments. It does not read the PSReadLine history file. |
| `Get-Variable` | `gv` | Global names and types, optionally by `-Name`. No values or `-ValueOnly`. |
| `Get-Job` | `gjb` | Local job ID, name, and state. Filter by one of `-Name`, `-Id`, or `-State`. |
| `Get-ExecutionPolicy` | | Effective policy, or policies by scope with `-List`. |

For example, `gcm Get-Process` can say the command is not loaded even when `ps pwsh`
has a preview. The first query checks this tab. The second reads Windows process data
directly. Neither preview imports a PowerShell module to find commands.

See [pipeline stages](PIPELINE-EXAMPLES.md#stages) for `Select-Object`, `Sort-Object`,
`Where-Object`, `Group-Object`, `Measure-Object`, `Get-Member`, and `Select-String`.
