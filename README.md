# PSychic

PSychic previews local files and PowerShell results **as you type** in Windows Terminal.
It reads the command line without running it. You keep your font, prompt, and PSReadLine key bindings.

For example, type `gc .\LIC` in a folder with a `LICENSE` file. PSychic suggests `LICENSE` in yellow.
Finish the file name and the suggestion changes to the contents of the file:

```text
PS> gc .\LICENSE -Head 3
 1 │ MIT License
 2 │
 3 │ Copyright (c) 2026 Marcus Markiewicz
```

The numbered rows are a temporary preview. **Ctrl+C** cancels the line.
**Enter runs the command normally**, including commands that change files.

## Quick Start

Use an interactive **PowerShell 7.7.1 x64** tab in Windows Terminal on Windows.
The tested setup uses PSReadLine 2.4.5. Windows PowerShell 5.1 is not supported.
You do not need a checkout, Rust, or the .NET SDK.

1. Install [PSychic from the PowerShell Gallery](https://www.powershellgallery.com/packages/PSychic)
   once for your account.

   ```powershell
   Install-PSResource PSychic -Repository PSGallery -Scope CurrentUser
   ```

2. Turn previews on in this tab.

   ```powershell
   Import-Module PSychic
   ```

3. Type `ps pwsh` and pause **before pressing Enter**. Look for the PowerShell
   processes above or below the prompt. Press **Ctrl+C** to clear the preview.

Previews can show actual file contents and command history. See [Safety and limits](docs/SAFETY-AND-LIMITS.md)
before sharing your screen. `Remove-Module PSychic` turns previews off in this tab.

## New tabs, updates, and removal

Installation does not edit your profile. To enable previews in new interactive tabs,
add `Import-Module PSychic` to `$PROFILE` after PSReadLine loads. If another module
owns the `PSConsoleHostReadLine` alias, use a clean tab instead.

Close tabs that loaded PSychic before changing versions. In a new `pwsh -NoProfile`
session, run `Update-PSResource PSychic -Repository PSGallery -Scope CurrentUser`
to update. Open a new tab to use the update. To use an older installed version,
start without a profile and run `Import-Module PSychic -RequiredVersion 0.1.0`.

To uninstall, remove the profile line, close tabs that loaded the module, and run
`Uninstall-PSResource PSychic -Scope CurrentUser` in a fresh tab.

## Try it

Type one example at a time. Pause after each edit to see the result.

| Type | Look for |
| --- | --- |
| `gci .\src -r -Filter *.cs` | Matching files inside subdirectories |
| `gc .\LICENSE -Tail 2` | The last two lines |
| `ps pwsh` | Local PowerShell processes and their memory use |
| `ps \| sort WS -Descending \| select Name,Id,WS -First 5` | The five largest working sets in the snapshot |
| `gsv \| group Status` | Service counts by status |
| `help gps` | Preview syntax and aliases for `Get-Process` |

PSychic recognizes a subset of PowerShell. It can also **estimate** what a file change
would affect. It does not intercept execution or guarantee that a command will succeed.
A yellow `(...)` means the result is incomplete.

## Guides

| Guide | Use it to |
| --- | --- |
| [Supported commands](docs/SUPPORTED-COMMANDS.md) | Look up commands, aliases, switches, and local system fields. |
| [File previews](docs/FILE-PREVIEWS.md) | Inspect structured files, filter recursive listings, and interpret change estimates. |
| [Pipeline examples](docs/PIPELINE-EXAMPLES.md) | Filter, sort, search, and summarize snapshots. |
| [Safety and limits](docs/SAFETY-AND-LIMITS.md) | Check what PSychic reads, what can appear on screen, and when it stops. |
| [Build and troubleshooting](docs/BUILD-AND-TROUBLESHOOTING.md) | Check prerequisites, run the tests, or diagnose a missing preview. |

Inspired by [Shellvetica](https://eieio.games/shellvetica/). PSychic uses a PowerShell module
instead of a custom font so it can read local files.

[MIT License](LICENSE) · Marcus Markiewicz
