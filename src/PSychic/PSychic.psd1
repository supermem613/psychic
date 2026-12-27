@{
    RootModule = 'PSychic.psm1'
    RequiredAssemblies = @('Wasmtime.Dotnet.dll', 'PSychic.dll')
    ModuleVersion = '0.1.0'
    GUID = 'bbce578f-4c5b-47f4-b5ea-afe5a01f46af'
    Author = 'Marcus Markiewicz'
    Description = 'Read-only previews at the PowerShell prompt.'
    PowerShellVersion = '7.7.1'
    CompatiblePSEditions = @('Core')
    FunctionsToExport = @('Read-PSychicLine')
    CmdletsToExport = @()
    VariablesToExport = @()
    AliasesToExport = @('PSConsoleHostReadLine')
    PrivateData = @{
        PSData = @{
            Tags = @('Windows', 'PSEdition_Core', 'PSReadLine', 'Preview')
            ProjectUri = 'https://github.com/supermem613/psychic'
            LicenseUri = 'https://github.com/supermem613/psychic/blob/main/LICENSE'
        }
    }
}
