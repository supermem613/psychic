# Safety and limits

[Quick Start](../README.md#quick-start) | [File previews](FILE-PREVIEWS.md) | [Troubleshooting](BUILD-AND-TROUBLESHOOTING.md#no-preview)

**PSychic does not execute the command you are typing.** It reads local data to
calculate a preview. Pressing **Enter** still submits the original line to PowerShell.
PSychic does not block commands or act as a substitute for `-WhatIf`.

## Data visible in the terminal

| Input | Information the preview can show |
| --- | --- |
| A literal path | File size, names, counts, or structure such as column headings and JSON keys |
| `Get-Content`, `Select-String`, a JSON member, or `Import-Csv` | Actual file text or stored values, including secrets if the file contains them |
| `Get-History` | Command lines from this tab, including their arguments |
| `Get-Variable` | Global variable names and types, without values |
| `Get-Acl` or a system query | Local permissions, process details, hardware information, or event headers |
| `Set-Content` | A summary of affected lines. The typed replacement remains visible in the command line. |

A structure preview can still read file bytes to find keys or headings. Treat names
and paths as visible information when sharing a screen. To stop previews in this tab,
run `Remove-Module PSychic`. PowerShell retains its normal history behavior.

## The host and the WebAssembly guest

1. [The prompt wrapper](../src/PSychic/PSychic.psm1) calls PSReadLine. A timer requests
   the current buffer and cursor position while the prompt waits for input. PSychic
   paints temporary terminal cells, not completion text. It clears them when input ends.
2. [The parser](../src/PSychic/Plan.cs) examines the PowerShell syntax tree. It accepts
   a fixed set of literal forms. It rejects redirections, multiple statements, script
   blocks, and dynamic expressions. It checks for the word `using` before parsing to
   avoid loading modules during discovery. This can also suppress a preview when the
   word appears in a quoted string.
3. [The host](../src/PSychic/PreviewSession.cs) copies the requested session metadata
   on the thread that owns this tab. Other reads run in sequence in the background.
   A new line, cursor position, directory, or row count cancels the previous request.
   An unchanged command is a snapshot, not a live monitor.
4. [The embedded Rust guest](../guest/src/formats.rs) receives copied data for parsing
   and formatting. [The .NET host](../src/PSychic/PreviewEngine.cs) rejects WebAssembly
   imports, limits execution, and checks returned data. The guest cannot open a file,
   call PowerShell, or request a network connection.
5. [The renderer](../src/PSychic/PanelContent.cs) separates data from hints. It clips
   wide rows and only restores cells that still match the preview. It does not try to
   undo unrelated terminal updates.

The WebAssembly restrictions apply **only to the guest**. The PowerShell module and
.NET host run in your PowerShell process with its permissions. The host performs the
reads and writes the preview to the console. Tests cover unchanged file fixtures and
rejected guests. They do not prove the entire process can never write to the system.
A paired Process Monitor trace with and without the module is still outstanding.

## Local paths

[LocalFiles](../src/PSychic/LocalFiles.cs) and [LocalVolume](../src/PSychic/LocalVolume.cs)
use existing objects on fixed local Windows volumes. The prompt also requires the
current PowerShell location to use the FileSystem provider.

- Use `.\file.txt`, `..\file.txt`, or a full drive path. UNC paths, mapped network
  drives, `SUBST` drives, device paths, alternate streams, `~`, and other providers
  such as `Env:` do not qualify for file reads.
- For an explicit NTFS directory junction, PSychic reads the mount-point record without
  following it implicitly. It validates the local target and keeps the typed path for
  display. Broken links and cycles do not qualify. Directory scans skip reparse points
  rather than following them into other trees.
- Offline files and files that require cloud recall are excluded. `-Force` does not
  override these restrictions. A missing preview is not proof a file is missing.
- Text reads use UTF-8 with or without a byte order mark, or UTF-16 with a byte order
  mark. Unsupported encodings, invalid text, and embedded null characters can prevent
  a preview. File hashes read bytes instead of decoding text.

## Limits and their effects

| Limit | Effect |
| --- | --- |
| 512 KiB of file data | A large text file can show a prefix or a bounded tail. Wildcard reads share the budget. A hash requires the complete file. |
| 1,024 directory entries visited | Counts entries examined, not just matches. Narrow the starting directory if a recursive result is incomplete. |
| 1,024 rows in a bounded read table | The provider checks for an extra row. Filters and totals operate on the captured rows before screen clipping. |
| 4 MiB guest exchange, 16 MiB guest memory | The exchange includes encoded text and metadata. Invalid output, a trap, or an exhausted execution budget can suppress a preview. |
| Available terminal cells | Only blank rows below the cursor are used in normal layout. The last-row overlay can temporarily cover earlier output. |

The file and directory budgets cover a measured 347,360-byte JSON file and a 626-entry
build tree. The table limit covered 550 processes, 312 services, and 179 loaded cmdlets
on the test machine. These are sample sizes, not promises about another computer.

## Reading the panel

| Marker | Meaning |
| --- | --- |
| Gray text with a numbered `│` gutter | File contents. The numbers refer to rows in this preview. |
| Cyan directory name ending in `\` | Directory in a regular listing |
| Yellow `›` or `!` | A suggested name or a read error |
| Yellow `+N more` | The preview knows how many lines or entries did not fit. |
| Yellow `(...)` | The snapshot is incomplete. The missing count is unknown. |
| Trailing yellow `...` | The row did not fit the width of the panel. |

The renderer uses single-cell markers. It replaces other non-ASCII characters in the
display with `?` to preserve column positions. The source file is unchanged.
