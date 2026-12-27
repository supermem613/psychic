param(
    [Parameter(Mandatory)] [version] $Version
)

$ErrorActionPreference = 'Stop'
Import-Module PSReadLine
$reader = Get-Command PSConsoleHostReadLine
$module = Import-Module PSychic -RequiredVersion $Version -PassThru
try {
    if ((Get-Command PSConsoleHostReadLine).ResolvedCommand.Name -ne 'Read-PSychicLine') {
        throw 'PSychic did not activate its reader.'
    }

    # Import alone does not load native Wasmtime or the embedded guest.
    $session = [PSychic.PreviewSession]::new()
    try {
        $line = 'gc .\LICENSE'
        $session.Update($line, $line.Length, $module.ModuleBase).GetAwaiter().GetResult()
        if ($session.Result -ne 'MIT License') {
            throw "Unexpected installed file preview: $($session.Result)"
        }
    } finally {
        $session.Dispose()
    }
} finally {
    Remove-Module PSychic
}
if ((Get-Command PSConsoleHostReadLine).Definition -ne $reader.Definition) {
    throw 'The original reader was not restored.'
}
