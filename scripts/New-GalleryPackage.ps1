param(
    [Parameter(Mandatory)] [string] $Destination,
    [string] $ReleaseTag
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot
$build = Join-Path $root 'src\PSychic\bin\Release\net11.0'
$manifest = Import-PowerShellDataFile "$build\PSychic.psd1"
$version = $manifest.ModuleVersion
if ($ReleaseTag -and $ReleaseTag -cne "v$version") {
    throw "Release tag $ReleaseTag does not match module version $version."
}

$stage = New-Item -ItemType Directory -Path "$Destination\PSychic"
$feed = New-Item -ItemType Directory -Path "$Destination\feed"
foreach ($file in 'PSychic.psd1', 'PSychic.psm1', 'PSychic.dll', 'Wasmtime.Dotnet.dll') {
    Copy-Item "$build\$file" $stage.FullName
}
$native = 'runtimes\win-x64\native'
$target = New-Item -ItemType Directory -Path "$stage\$native"
Copy-Item "$build\$native\wasmtime.dll" $target.FullName
Copy-Item "$root\LICENSE" $stage.FullName

$notices = "$stage\THIRD-PARTY-NOTICES.txt"
$wasmtime = ([xml](Get-Content "$root\src\PSychic\PSychic.csproj" -Raw)).Project.ItemGroup.PackageReference |
    Where-Object Include -eq 'Wasmtime'
"Wasmtime $($wasmtime.Version) and Wasmtime for .NET - Apache-2.0 WITH LLVM-exception" |
    Set-Content $notices
$license = Invoke-RestMethod "https://raw.githubusercontent.com/bytecodealliance/wasmtime/v$($wasmtime.Version)/LICENSE"
if ($license -notmatch 'LLVM Exceptions?') { throw 'Unexpected Wasmtime license.' }
Add-Content $notices $license
$metadata = cargo metadata --locked --manifest-path "$root\guest\Cargo.toml" --format-version 1 --filter-platform wasm32-unknown-unknown |
    ConvertFrom-Json
foreach ($crate in $metadata.packages | Where-Object source | Sort-Object name, version) {
    $licenses = Get-ChildItem (Split-Path $crate.manifest_path) -File -Filter '*LICENSE*' | Sort-Object Name
    if (!$licenses) { throw "Missing license for $($crate.name)" }
    Add-Content $notices "`n$($crate.name) $($crate.version) - $($crate.license)"
    foreach ($file in $licenses) {
        Add-Content $notices (Get-Content $file.FullName -Raw)
    }
}

Test-ModuleManifest "$stage\PSychic.psd1" | Out-Null
$errors = Invoke-ScriptAnalyzer -Path $stage.FullName -Recurse -Severity Error
if ($errors) { throw ($errors | Out-String) }

$repo = "PSychic-$([guid]::NewGuid())"
Register-PSResourceRepository -Name $repo -Uri $feed.FullName -Trusted
try {
    Publish-PSResource -Path $stage.FullName -Repository $repo
    Install-PSResource PSychic -Repository $repo -Version $version -Scope CurrentUser -Reinstall
} finally {
    Unregister-PSResourceRepository -Name $repo
}

& "$PSHOME\pwsh.exe" -NoProfile -NonInteractive -File "$root\tests\Test-InstalledModule.ps1" -Version $version
