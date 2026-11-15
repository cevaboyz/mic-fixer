#Requires -Version 5.1
[CmdletBinding()]
param([string]$OutputPath)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$sources = @('Controller.cs', 'CoreAudio.cs', 'Evidence.cs', 'Preferences.cs', 'Features.cs', 'Interface.cs', 'Layout.cs', 'Desktop.cs') | ForEach-Object { Join-Path $PSScriptRoot ('src\' + $_) }
if ([string]::IsNullOrWhiteSpace($OutputPath)) { $OutputPath = Join-Path $PSScriptRoot 'MicFixer.exe' }
$output = [IO.Path]::GetFullPath($OutputPath)
$temporary = Join-Path $PSScriptRoot ('MicFixer-build-' + [Guid]::NewGuid().ToString('N') + '.exe')
try {
    $compiler = New-Object Microsoft.CSharp.CSharpCodeProvider
    $parameters = New-Object System.CodeDom.Compiler.CompilerParameters
    $parameters.GenerateExecutable = $true
    $parameters.GenerateInMemory = $false
    $parameters.TreatWarningsAsErrors = $true
    $parameters.CompilerOptions = '/target:winexe /optimize+'
    $parameters.OutputAssembly = $temporary
    foreach ($reference in @('System.dll','System.Core.dll','System.Drawing.dll','System.Windows.Forms.dll')) { [void]$parameters.ReferencedAssemblies.Add($reference) }
    foreach ($fontFile in Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'assets\fonts') -Filter '*.ttf') { [void]$parameters.EmbeddedResources.Add($fontFile.FullName) }
    try { $result = $compiler.CompileAssemblyFromFile($parameters, [string[]]$sources) }
    finally { $compiler.Dispose() }
    if ($result.Errors.HasErrors) { throw (($result.Errors | ForEach-Object { $_.ToString() }) -join "`n") }
    Copy-Item -LiteralPath $temporary -Destination $output -Force
    Write-Output ('Pronto: ' + $output)
}
finally { if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary -Force } }
