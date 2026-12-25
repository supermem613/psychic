# PSychic

PSychic previews local files and PowerShell results **as you type** in Windows Terminal.
It reads the command line without running it. You keep your font, prompt, and PSReadLine key bindings.

For example, type `gc .\LIC` in this repository. PSychic suggests `LICENSE` in yellow.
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
The tested setup uses PSReadLine 2.4.5. Build from source with the **.NET 11 SDK**
and **Rust** with Cargo and rustup. See [Build and troubleshooting](docs/BUILD-AND-TROUBLESHOOTING.md)
for tool checks and the local SDK option.

1. Clone the repository. If you already have a checkout, start in its root directory.

   ```powershell
   git clone https://github.com/supermem613/psychic.git
   Set-Location .\psychic
   ```

2. Add the WebAssembly target once, then build the module. The build runs Cargo automatically.

   ```powershell
   rustup target add wasm32-unknown-unknown
   dotnet build .\src\PSychic\PSychic.csproj -c Release
   ```

3. Load PSychic in this tab. Import the **built** manifest, not the one next to the source files.

   ```powershell
   Import-Module .\src\PSychic\bin\Release\net11.0\PSychic.psd1
   ```

4. Type `gc .\LICENSE -Head 3` and pause **before pressing Enter**. Look for the numbered
   lines above or below the prompt. Press **Ctrl+C** to clear them.

To turn previews off, run `Remove-Module PSychic` or close the tab.
These steps do not edit your PowerShell profile. In a new tab, repeat step 3 from the repository root.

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
