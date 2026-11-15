#Requires -Version 5.1
<# Regression for the shutdown NullReferenceException. No microphone worker is started. #>
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ([Threading.Thread]::CurrentThread.GetApartmentState() -ne 'STA') { throw 'Eseguire con powershell.exe -STA.' }
$root = Split-Path -Parent $PSScriptRoot
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$assembly = [Reflection.Assembly]::LoadFrom((Join-Path $root 'MicFixer.exe'))
$flags = [Reflection.BindingFlags]'NonPublic,Instance'
$formType = $assembly.GetType('MicFixer.V6.MainForm', $true)
$themeType = $assembly.GetType('MicFixer.V6.Theme', $true)
$constructor = $formType.GetConstructors($flags)[0]
$log = Join-Path $PSScriptRoot ('desktop-regression-' + [Guid]::NewGuid().ToString('N') + '.log')
$form = $null
try {
    $form = $constructor.Invoke([object[]]@($true, $true, 0, [string]$log, $null))
    $tray = $formType.GetField('tray', $flags).GetValue($form)
    $menu = $tray.ContextMenuStrip
    $logger = $formType.GetField('fileLog', $flags).GetValue($form)
    if ($null -eq $menu -or $null -eq $logger) { throw 'Fixture incompleta.' }
    if ($form.Font.FontFamily.Name -ne 'IBM Plex Mono') { throw 'Font monospace incorporato non caricato.' }
    $card = $formType.GetField('card', $flags).GetValue($form)
    $bigFont = $card.GetType().GetField('big', $flags).GetValue($card)
    if ($bigFont.FontFamily.Name -ne 'Space Grotesk') { throw 'Font titoli incorporato non caricato.' }
    Write-Output 'PASS Font IBM Plex Mono e Space Grotesk incorporati e caricati'
    $form.Dispose()
    if (-not $form.IsDisposed -or -not $menu.IsDisposed -or $tray.Visible) { throw 'Risorse della finestra ancora attive.' }
    $thread = $logger.GetType().GetField('thread', $flags).GetValue($logger)
    if ($thread.IsAlive) { throw 'Writer log ancora attivo dopo Dispose.' }
    Write-Output 'PASS Primo rilascio: finestra, menu tray e writer arrestati'
    $form.Dispose()
    $form.Dispose()
    Write-Output 'PASS Dispose ripetuto senza NullReferenceException (regressione chiusura)'
    $logger.Dispose()
    Write-Output 'PASS Rilascio ripetuto del writer log'
}
finally {
    if ($null -ne $form) { $form.Dispose() }
    $themeType.GetMethod('Shutdown', [Reflection.BindingFlags]'NonPublic,Static').Invoke($null, $null)
    if (Test-Path -LiteralPath $log) { Remove-Item -LiteralPath $log -Force }
}
