#Requires -Version 5.1
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

# Parser validation also covers the launcher without executing it.
foreach ($file in Get-ChildItem -LiteralPath $root -Filter '*.ps1' -Recurse) {
    $tokens = $null; $parseErrors = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile($file.FullName, [ref]$tokens, [ref]$parseErrors)
    if ($parseErrors.Count -gt 0) { throw ($parseErrors | Out-String) }
}
if (-not ('MicFixer.V6.Tests.Suite' -as [type])) {
    if ('MicFixer.V6.Monitor' -as [type]) { throw 'Eseguire i test in un nuovo processo PowerShell (-NoProfile -File tests\Run-Tests.ps1).' }
    Add-Type -Path @((Join-Path $root 'src\Controller.cs'), (Join-Path $root 'src\CoreAudio.cs'), (Join-Path $root 'src\Evidence.cs'), (Join-Path $root 'src\Preferences.cs'), (Join-Path $PSScriptRoot 'ControllerTests.cs'), (Join-Path $PSScriptRoot 'FeatureTests.cs'))
}
[MicFixer.V6.Tests.Suite]::Run()
[MicFixer.V6.Tests.FeatureSuite]::Run($PSScriptRoot)
