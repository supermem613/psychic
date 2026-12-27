# Build and troubleshooting

[Quick Start](../README.md#quick-start) | [Command reference](SUPPORTED-COMMANDS.md) | [Safety and limits](SAFETY-AND-LIMITS.md)

## Check the installed module

After the [Quick Start](../README.md#quick-start), run `Get-Module PSychic` and
`(Get-Command PSConsoleHostReadLine).ResolvedCommand.Name`. Expect `PSychic`
and `Read-PSychicLine`. If nothing appears as you type, see [No preview](#no-preview).
The SDK and Rust requirements below apply only to contributors.

## Check the build tools

Use an interactive PowerShell tab in Windows Terminal. Run these checks from the
repository root. The table lists the tested setup, not a compatibility guarantee
for other versions.

| Component | Tested setup | How to check |
| --- | --- | --- |
| Windows host | Windows x64, Windows Terminal 1.25.3131.0 | Check Windows Terminal **Settings > About**. |
| [PowerShell](https://github.com/PowerShell/PowerShell/releases/tag/v7.7.1) | 7.7.1, Core edition, x64 process | `$PSVersionTable` and `[System.Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture` |
| PSReadLine | 2.4.5 loaded in this tab | `Get-Module PSReadLine` |
| [.NET SDK](https://dotnet.microsoft.com/download/dotnet/11.0) | 11.0.101, targeting `net11.0` | `dotnet --version` and `dotnet --list-sdks` |
| [Rust](https://rustup.rs/) | Cargo 1.100.1, Rust 2024 edition, Windows MSVC toolchain | `cargo --version` and `rustup show` |
| WebAssembly target | `wasm32-unknown-unknown` | `rustup target list --installed` |

The [module manifest](../src/PSychic/PSychic.psd1) requires PowerShell 7.7.1 or later.
Windows PowerShell 5.1 cannot load it. Session queries depend on PowerShell 7.7.1
internals, so a newer shell may import the module but lack some previews.

Install the SDK, not just the .NET runtime. If Rust reports a missing MSVC linker,
install the **Desktop development with C++** workload and a Windows SDK through
Visual Studio Build Tools. The first build needs access to the NuGet and Cargo
dependencies unless they are already cached.

## Build and load

For a source build, start in the repository root. To get a new checkout:

```powershell
git clone https://github.com/supermem613/psychic.git
Set-Location .\psychic
```

```powershell
rustup target add wasm32-unknown-unknown
dotnet build .\src\PSychic\PSychic.csproj -c Release
```

The [project](../src/PSychic/PSychic.csproj) runs Cargo with [the locked dependency graph](../guest/Cargo.lock)
and embeds the guest in `PSychic.dll`. Keep the output directory intact. The manifest
loads both `PSychic.dll` and `Wasmtime.Dotnet.dll`, and the engine loads
`runtimes\win-x64\native\wasmtime.dll` relative to the managed assembly.

**Local SDK option:** If you have already installed .NET 11 under `.dotnet` in the
checkout, use its executable instead of the system `dotnet` for both build and test.
Git does not include this directory.

```powershell
.\.dotnet\dotnet.exe --version
.\.dotnet\dotnet.exe build .\src\PSychic\PSychic.csproj -c Release
```

After a successful build, run these commands in the interactive tab:

```powershell
Import-Module .\src\PSychic\bin\Release\net11.0\PSychic.psd1 -ErrorAction Stop
Get-Module PSychic
(Get-Command PSConsoleHostReadLine).ResolvedCommand.Name
```

Expect module `PSychic` and reader `Read-PSychicLine`. Now **type** `gc .\LICENSE -Head 3`
without submitting it. Pause until the first row shows `MIT License`. Press **Ctrl+C**
to clear the preview. The command should not appear as executed output.

## Unload or rebuild

Run `Remove-Module PSychic` to remove the reader alias in this tab. Check that
`Get-Module PSychic` returns nothing. A PowerShell process can retain loaded .NET
assemblies after the module unloads. Close tabs that loaded this build before
replacing its binaries. Use a new tab to load the rebuilt version.

Importing the build by path does not install a package. For Gallery installations,
see [updates and removal](../README.md#new-tabs-updates-and-removal).

## No preview

1. **Check the tab.** Start a fresh interactive `pwsh -NoProfile` session in Windows
   Terminal. From the repository root, repeat the import and reader checks above.
   If PSReadLine is absent, run `Import-Module PSReadLine` before importing PSychic.
   A script, redirected input, or `pwsh -Command` does not exercise the interactive reader.
2. **Check the display.** Try a wide window, a short command, and blank space below
   the prompt. The timer uses a 300 ms interval. The first preview can take more than
   one interval. At the bottom of the screen, PSychic uses space above the prompt.
   It skips that overlay for wrapped, multiline, or non-ASCII input.
3. **Check the location.** Run `Get-Location`. Use a directory on a fixed local disk.
   Try `gc .\LICENSE` in the checkout. See [local paths](SAFETY-AND-LIMITS.md#local-paths)
   for junctions and excluded locations.
4. **Check the syntax.** Start with `ps pwsh`, then add one pipeline stage at a time.
   Try `help gps` for the supported options. A command can be valid PowerShell but
   have [no preview](PIPELINE-EXAMPLES.md#when-a-pipeline-has-no-preview).

| Symptom | Action |
| --- | --- |
| `NETSDK1045` or no SDK for `net11.0` | Check which SDK `dotnet --version` selects in this directory. Use .NET 11. |
| Cargo cannot find `core` for the target | Add `wasm32-unknown-unknown` to the active Rust toolchain, then rebuild. |
| Missing DLL or Wasmtime error | Import the built manifest from a complete x64 output directory. Check the native DLL path above. |
| `Command not loaded` | Use `help` for preview syntax. `Get-Command` previews only what is already loaded. |
| `Session metadata unavailable` | Check the PowerShell version and use a local session. PSychic skips incompatible engine tables. |
| `Local snapshot unavailable` | The system query failed or access was denied. Try a different local source. |
| `(...)` or `...` | [Check the marker](SAFETY-AND-LIMITS.md#reading-the-panel) before treating the result as complete. |

## Run the tests

From the repository root, use the same SDK as the build. Windows tests include
live local providers and NTFS junction fixtures. The Rust tests run on the host.

```powershell
dotnet test .\tests\PSychic.Tests\PSychic.Tests.csproj -c Release -e PSExecutionPolicyPreference=RemoteSigned -e "PSModulePath=$PSHOME\Modules"
cargo test --manifest-path .\guest\Cargo.toml --locked
cargo fmt --manifest-path .\guest\Cargo.toml --check
cargo clippy --manifest-path .\guest\Cargo.toml --locked --all-targets -- -D warnings
```

The test host imports the locally built script module. The `-e` options let it
load local scripts and discover the bundled PSReadLine without changing your
machine or account settings. Reader restoration tests need PSReadLine on the
module search path to detect accidental imports.

Prompt tests simulate terminal cells. To check your actual terminal, repeat the
[Quick Start](../README.md#quick-start) at the bottom of the window and confirm that
cancelling restores the previous output.
