# Pipeline examples

[Quick Start](../README.md#quick-start) | [Command reference](SUPPORTED-COMMANDS.md) | [Safety and limits](SAFETY-AND-LIMITS.md)

Start with a supported read, then add one stage at a time. For example, type each
line below separately. Pause before Enter to inspect the preview.

```powershell
ps
ps | where WS -gt 100MB
ps | where WS -gt 100MB | sort WS -Descending
ps | where WS -gt 100MB | sort WS -Descending | select Name,Id,WS -First 5
```

The last line shows up to five processes with the largest working sets above 100 MiB.
`WS` is in bytes. If the result is empty, try removing the filter.

PSychic takes a local snapshot and applies the stages to **copied fields**. It does
not send objects through PowerShell. Filtering and aggregation happen before the panel
cuts the result to fit. A yellow `(...)` means the source was incomplete, so even a
single count or sum can cover only part of the data.

## Stages

Use these after a [supported read](SUPPORTED-COMMANDS.md). `Get-ChildItem` and
line-based `Get-Content` work too. `Import-Csv`, `Get-Content -Raw`, JSON member lookups,
and file change estimates cannot feed these stages.

| Command | Short forms | Accepted form and result |
| --- | --- | --- |
| `Where-Object` | `where`, `?` | One field, one comparison, and one literal. Use `-eq`, `-ne`, `-gt`, `-ge`, `-lt`, `-le`, `-like`, or `-notlike`. |
| `Sort-Object` | `sort` | One or more fields, optionally `-Descending` and `-Unique`. Sorts on the named fields in order. |
| `Select-Object` | `select` | Optional fields, `-Skip`, either `-First` or `-Last`, and `-Unique`. Keeps the first occurrence of each distinct selection on the page. |
| `Group-Object` | `group` | One field, optionally `-NoElement`. Returns `Count` and `Name`, without the original objects. |
| `Measure-Object` | `measure` | Count rows, or specify a numeric field with `-Sum`, `-Average`, `-Minimum`, or `-Maximum`. |
| `Get-Member` | `gm` | Copied fields and, for known types, public method signatures. Filter by `-Name`. Methods are never invoked. |
| `Select-String` | `sls` | One pattern with optional `-SimpleMatch` and `-CaseSensitive`. Returns `Line` and `LineNumber`. |

For field arguments, use positional names or `-Property`. Separate multiple fields
with commas. For `-like` and `-notlike`, use `*` or `?` rather than bracket ranges.
Numeric literals such as `1KB` and `0x10000` use their PowerShell numeric values.
A comparison that cannot convert the operand to the field's numeric type gets no preview.

## Find the field before filtering

Type `ps | gm` to inspect the snapshot or `ps | gm Work` to narrow the list.
`Get-Member` describes what the preview knows about, not every runtime property.
A projection removes fields you did not select. Sort on `WS` before you drop it:

```powershell
ps | sort WS -Descending | select Name,Id -First 5
```

## Inspect a checkout

From the repository root:

```powershell
gci .\src -File -Recurse -Filter *.cs | sort Length -Descending | select Name,Length -First 3
gci .\src\PSychic -File | group Extension | sort Count -Descending
gci .\src\PSychic -File | measure Length -Sum -Maximum
gc .\LICENSE | measure
```

Directory entries have no numeric length. Use `-File` for size totals.
With `-Name`, a listing supplies only names. A text read supplies `Line`,
`LineNumber`, and `Length`. Line numbers are relative to the text snapshot.
A count without a property counts rows. A count with a property skips null values.

## Search text

```powershell
sls -Pattern 'license' -Path .\LICENSE -SimpleMatch
gc .\LICENSE | sls '^Copyright' -CaseSensitive
ps | select Name | sls 'pwsh' -SimpleMatch
```

A direct search needs a path. A pipeline search takes its text from `Line`, `Value`,
or a single selected column. Select one column before searching a multi-column table.
Search ignores case by default. The regular expression engine uses .NET nonbacktracking
mode. Lookarounds and backreferences are unsupported. Use `-SimpleMatch` for literal text.

## When a pipeline has no preview

| Instead of | Try | Reason |
| --- | --- | --- |
| `ps \| where { $_.Name -like 'pw*' }` | `ps \| where Name -like 'pw*'` | Script blocks would require evaluation. |
| `ps -Id $PID` | `ps pwsh` or a numeric ID | PSychic does not substitute variables. |
| `ps \| sort CPU -d` | `ps \| sort CPU -Descending` | The abbreviation conflicts with another parameter. |
| `gc .\LICENSE -Raw \| measure` | `gc .\LICENSE \| measure` | The pipeline needs rows, not a raw string. |
| `gci \| select Name \| sort Length` | `gci \| sort Length \| select Name` | The first projection removed `Length`. |

An unsupported stage cancels the preview for the entire pipeline. PSychic does not
show an intermediate result as if it were the final answer.
