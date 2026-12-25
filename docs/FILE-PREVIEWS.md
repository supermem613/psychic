# File previews

[Quick Start](../README.md#quick-start) | [Command reference](SUPPORTED-COMMANDS.md) | [Safety and limits](SAFETY-AND-LIMITS.md)

To inspect a file without displaying its contents, type a quoted path such as
`'.\LICENSE'` and leave the cursor on it. To read its contents, type `gc .\LICENSE`.
Press **Ctrl+C** to discard the line. A bare script path can run the script if you press Enter.

## Paths and wildcards

Use a relative path such as `..\logs\app.log` or a fully qualified path on a fixed local
drive. Quote paths that contain spaces. PSychic also recognizes a literal path under
the cursor in a simple command it does not otherwise model. In that case, the panel
describes the path only. It does not predict the command's output.

- For listings, text reads, and removal estimates, put `*` or `?` in the last path component.
  Use `gci -r *.txt` rather than `gci .\*\*.txt`.
- `Get-Item`, `Get-ItemProperty`, `Get-ItemPropertyValue`, `Test-Path`, `Resolve-Path`,
  and direct `Select-String` reads also support simple leaf patterns with `-Path`.
- For a name containing brackets, type `gc -LiteralPath '.\notes[1].txt'`.
  PSychic does not expand bracket expressions. A literal path with `*` or `?` gets no preview.
- A directory junction in the current directory or typed path can resolve to a validated
  local directory. A recursive scan skips junctions it discovers. See [path limits](SAFETY-AND-LIMITS.md#local-paths).

## Directory listings

`ls`, `dir`, and `gci` all preview `Get-ChildItem`. A normal listing shows directories
first, with a trailing backslash. Add `-Name` to omit that marker.

| Type | Result |
| --- | --- |
| `ls -Directory` | Directories in the current directory |
| `gci -r *.txt` | Text files and other names matching `*.txt` at each depth |
| `gci .\src -Recurse -File -Filter *.cs` | C# files below `src`, including files inside directories whose names do not match |
| `dir -Depth 1 -Filter *.json` | Matches in the current directory and one level below it |
| `gci -Force` | Include hidden entries |
| `gci -Hidden -File` | Only hidden files |

`-Depth` implies recursion. Depth zero only inspects the starting directory.
`-Recurse` accepts `-r` or `-s`. Attribute shortcuts are `-af` (`-File`),
`-ad` (`-Directory`), `-ah` or `-h` (`-Hidden`), `-ar` (`-ReadOnly`), and
`-as` (`-System`). Do not combine `-File` and `-Directory`.

## Text and suggestions

1. From the repository root, type `gc .\LIC`. A yellow `› LICENSE` suggests a matching
   name in the same directory. It does not insert text. Directories come first.
   Hidden entries stay out of suggestions unless you specify `-Force`.
2. Complete the name: `gc .\LICENSE`. The panel switches to numbered text.
   `cat` and `type` work too.
3. Append `-Head 3` to show the first three lines, or replace it with `-Tail 3`
   for the last three. Numbers start at 1 in the preview window, even for a tail.

`-Head` and `-First` mean `-TotalCount`. `-Last` means `-Tail`. Choose one window,
or use `-Raw` without a window. A raw text preview still displays rows.

For `gc .\logs\*.log -Tail 2`, PSychic selects the last two lines **per file** in
name order and combines the results under one byte limit. For a single large file,
`-Tail` reads from the end and drops an incomplete first line.

Missing-name suggestions apply to direct text and JSON reads. An exact match takes
priority. If no candidate matches, a confirmed missing file shows `! File not found`.
A missing parent or a directory in place of a file has a different message.

## Structured files

These examples assume the named files exist. A path preview shows structure.
An explicit read can display stored data.

| Path under the cursor | Structure shown |
| --- | --- |
| Directory | Counts of files and directories |
| `.json` | Top-level object keys, array count, or a scalar indication |
| `.csv` | Column headings |
| `.xml` | Root and direct child element names |
| `.yaml`, `.yml` | Top-level keys in the first document's mapping |
| `.ps1` | Recognizable function and parameter names. The scanner does not run the script and can stop at complex syntax. |
| Other readable text, including `.log` | Byte and line counts |

For a file called `package.json` containing `{"scripts":{"test":"run tests"}}`:

| Type | Preview |
| --- | --- |
| `'.\package.json'` | `object keys: scripts` |
| `gc .\package.json -Raw \| ConvertFrom-Json` | `keys: scripts` |
| `(gc .\package.json -Raw \| ConvertFrom-Json).scripts.test` | `run tests` |

Use simple dotted names. An object member yields its keys, an array yields its count,
and a scalar yields its value. This special two-command form does not accept additional
pipeline stages or options on `ConvertFrom-Json`.

`ipcsv .\people.csv` pairs the column names with values from the first data record.
Quoted CSV fields work. If the read is incomplete, the preview can show headings only.
A malformed-data hint describes the bytes PSychic could read, not necessarily the whole file.

## Change estimates

**Do not press Enter to preview a change.** Enter submits the real command to PowerShell.
The panel is not a confirmation prompt. Use **Ctrl+C** to cancel.

| Command and shortcuts | Accepted input | Meaning of the estimate |
| --- | --- | --- |
| `Remove-Item`, `rm`, `ri`, `del`, `erase`, `rd`, `rmdir` | One path or leaf pattern, optionally `-Recurse` and `-Force` | File and directory counts plus logical bytes. This is not a free-space prediction. |
| `Move-Item`, `mv`, `mi`, `move` | One source and one literal `-Destination` | Destination path or conflict. For an existing directory, the estimate includes the source name. |
| `New-Item`, `ni` | Path, optional `-Name`, and `-ItemType` or `-Type` of `File` or `Directory` | Whether the target name is available. Default: file. |
| `mkdir`, `md` | One literal directory path | Directory availability or conflict |
| `Set-Content` | One path and a literal string, positional or `-Value` | Old and new line ranges and counts, unchanged text, or changed line endings. The panel omits both texts. |

A recursive removal estimate descends into directories matched by the removal pattern.
A recursive listing can descend through nonmatching directories. A directory estimate
without recursion is incomplete. PSychic declines move and removal estimates that target
a junction itself or a drive root.

For `Set-Content`, the comparison includes a trailing Windows newline. If the old file
exceeds the read limit, the panel reports that change data is unavailable. Permissions
and concurrent edits can still change the outcome of any command.
